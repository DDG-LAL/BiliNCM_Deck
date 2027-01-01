using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BiliNetEaseIntegratedApp
{
    /// <summary>
    /// 1.1.3 scope: automatic welcome and timed announcements.
    /// Sends through the existing Bilibili danmaku sender; the future AI-radio
    /// phase will replace this output layer with TTS.
    /// </summary>
    internal sealed class InteractionService : IDisposable
    {
        private const int SendIntervalMs = 1200;
        private const int QueueLimit = 80;

        private readonly Func<string> _getCookie;
        private readonly Func<long> _getRealRoomId;
        private readonly Func<long> _getShortRoomId;
        private readonly Func<long> _getSelfUid;
        private readonly Func<int> _getLiveStatus;
        private readonly Action<string, ConsoleColor> _log;
        private readonly bool _dryRun;
        private readonly string _baseDir;
        private readonly string _configPath;

        private readonly object _configLock = new object();
        private InteractionConfig _config;

        private readonly object _queueLock = new object();
        private readonly List<OutboundMessage> _queue = new List<OutboundMessage>();
        private readonly SemaphoreSlim _queueSignal = new SemaphoreSlim(0);
        private DateTime _nextSendAt = DateTime.MinValue;
        private readonly Dictionary<string, DateTime> _recentSent = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly object _recentLock = new object();

        private readonly object _stateLock = new object();
        private readonly List<NameEntry> _welcomeBuffer = new List<NameEntry>();
        private DateTime _welcomeDueAt = DateTime.MaxValue;
        private readonly Dictionary<string, DateTime> _welcomeLast = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        private DateTime _nextAnnouncementAt = DateTime.MinValue;
        private int _announcementIndex;
        private string _lastAnnouncement = "";
        private bool _wasLive;
        private int _simSeq;

        private CancellationTokenSource? _cts;
        private Task? _queueTask;
        private Task? _maintenanceTask;

        public InteractionService(
            Func<string> getCookie,
            Func<long> getRealRoomId,
            Func<long> getShortRoomId,
            Func<long> getSelfUid,
            Func<int> getLiveStatus,
            Action<string, ConsoleColor> log,
            bool dryRun = false)
        {
            _getCookie = getCookie;
            _getRealRoomId = getRealRoomId;
            _getShortRoomId = getShortRoomId;
            _getSelfUid = getSelfUid;
            _getLiveStatus = getLiveStatus;
            _log = log;
            _dryRun = dryRun;

            _baseDir = AppContext.BaseDirectory;
            _configPath = Path.Combine(_baseDir, "interaction-config.json");
            InteractionLog.Init(_baseDir);
            _config = LoadConfig();
        }

        public bool DryRun => _dryRun;

        public void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            _queueTask = Task.Run(() => QueueLoopAsync(_cts.Token));
            _maintenanceTask = Task.Run(() => MaintenanceLoopAsync(_cts.Token));
            ScheduleNextAnnouncement(DateTime.Now);
            string mode = _dryRun ? "（演练模式：不实际发送）" : "";
            _log($">>> [互动] 已加载{mode}：自动欢迎={(_config.thanks.enabled ? "开" : "关")} 定时公告={(_config.announcements.enabled ? "开" : "关")}", ConsoleColor.Gray);
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { }
            try { _queueSignal.Release(); } catch { }
            try { _queueTask?.Wait(1500); } catch { }
            try { _maintenanceTask?.Wait(1000); } catch { }
            try { _cts?.Dispose(); } catch { }
            _cts = null;
        }

        public void OnLiveStatusChanged(int status)
        {
            bool live = status == 1;
            if (_dryRun)
            {
                _wasLive = live;
                return;
            }
            if (live && !_wasLive)
            {
                ResetSession();
                ScheduleNextAnnouncement(DateTime.Now);
            }
            else if (!live && _wasLive)
            {
                ClearRuntime();
            }
            _wasLive = live;
        }

        public void OnRoomChanged()
        {
            ResetSession();
            ScheduleNextAnnouncement(DateTime.Now);
        }

        public void ReloadConfig()
        {
            var cfg = LoadConfig();
            lock (_configLock) _config = cfg;
            ScheduleNextAnnouncement(DateTime.Now);
            _log(">>> [互动] 配置已重新加载", ConsoleColor.Gray);
        }

        public string GetConfigJson()
        {
            var cfg = SnapshotConfig();
            var payload = new
            {
                ok = true,
                config = cfg,
                status = BuildStatusObject()
            };
            return JsonConvert.SerializeObject(payload);
        }

        public string SaveConfigJson(string body)
        {
            try
            {
                var root = JObject.Parse(body ?? "{}");
                var configToken = root["config"] ?? root;
                var cfg = configToken.ToObject<InteractionConfig>() ?? new InteractionConfig();
                cfg = cfg.Normalize();
                SaveConfig(cfg);
                lock (_configLock) _config = cfg;
                ScheduleNextAnnouncement(DateTime.Now);
                InteractionLog.Append(new InteractionLogEntry
                {
                    module = "config",
                    action = "save",
                    ok = true,
                    detail = "interaction config saved"
                }, false);
                return GetConfigJson();
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { ok = false, error = "save_failed:" + ex.GetType().Name });
            }
        }

        public string GetStatusJson()
        {
            return JsonConvert.SerializeObject(new { ok = true, status = BuildStatusObject() });
        }

        public string GetLogsJson(int limit, bool detail)
        {
            limit = Math.Min(500, Math.Max(1, limit));
            var logs = InteractionLog.ReadRecent(limit, detail);
            return JsonConvert.SerializeObject(new { ok = true, logs = logs, detailed = detail });
        }

        public string SimulateJson(string body)
        {
            if (!_dryRun)
                return JsonConvert.SerializeObject(new { ok = false, error = "simulation_disabled" });
            try
            {
                var root = JObject.Parse(body ?? "{}");
                string evt = GetStr(root, "event").Trim().ToLowerInvariant();
                string uidText = GetStr(root, "uid").Trim();
                if (uidText.Length == 0) uidText = "900001";
                long simUid = long.TryParse(uidText, out long parsedUid) ? parsedUid : 900001;
                string name = GetStr(root, "name").Trim();
                if (name.Length == 0) name = "测试观众Official";
                long seq = Interlocked.Increment(ref _simSeq);
                long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                long unique = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L + (seq % 1000);

                switch (evt)
                {
                    case "enter":
                        HandleRawEvent("INTERACT_WORD", BuildInteractWord(simUid, name, 1, nowSec));
                        break;
                    case "announcement":
                        if (!_config.announcements.enabled)
                            return JsonConvert.SerializeObject(new { ok = false, error = "announcements_disabled" });
                        if (!EnqueueAnnouncementNow(DateTime.Now))
                            return JsonConvert.SerializeObject(new { ok = false, error = "announcement_not_queued" });
                        ScheduleNextAnnouncement(DateTime.Now);
                        break;
                    case "flush":
                        FlushNow();
                        break;
                    case "clear_queue":
                        ClearQueue("sim_clear");
                        break;
                    case "reset":
                        ResetSimulationState();
                        break;
                    default:
                        return JsonConvert.SerializeObject(new { ok = false, error = "unknown_event", seq = unique });
                }
                return JsonConvert.SerializeObject(new { ok = true, dryRun = true, @event = evt });
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { ok = false, error = "simulate_failed:" + ex.GetType().Name, detail = ex.Message });
            }
        }

        public void FlushNow()
        {
            FlushWelcome(DateTime.Now.AddMinutes(1));
        }

        public void HandleRawEvent(string cmd, string json)
        {
            try
            {
                var cfg = _config;
                if (cfg.logDetailed)
                {
                    InteractionLog.Append(new InteractionLogEntry
                    {
                        module = "event",
                        @event = cmd,
                        action = "received",
                        ok = true,
                        content = json
                    }, true);
                }
                if (!string.Equals(cmd, "INTERACT_WORD", StringComparison.OrdinalIgnoreCase)) return;
                if (!cfg.thanks.enabled || !IsLive()) return;
                var root = JObject.Parse(json ?? "{}");
                var data = root["data"] as JObject;
                if (data == null) return;
                string uid = GetStr(data, "uid");
                if (uid.Length == 0 || IsSelf(uid)) return;
                int type = GetInt(data, "msg_type", 0);
                if (type == 1)
                {
                    string name = GetStr(data, "uname");
                    OnEnter(uid, name, cfg);
                }
            }
            catch (Exception ex)
            {
                InteractionLog.Append(new InteractionLogEntry
                {
                    module = "event",
                    @event = cmd,
                    ok = false,
                    error = ex.GetType().Name,
                    detail = ex.Message
                }, _config.logDetailed);
            }
        }

        private void OnEnter(string uid, string name, InteractionConfig cfg)
        {
            if (string.IsNullOrWhiteSpace(uid) || IsSelf(uid)) return;
            var now = DateTime.Now;
            lock (_stateLock)
            {
                if (_welcomeLast.TryGetValue(uid, out var last) &&
                    now - last < TimeSpan.FromMinutes(cfg.thanks.welcomeCooldownMinutes))
                    return;
                _welcomeLast[uid] = now;
                _welcomeBuffer.Add(new NameEntry
                {
                    uid = uid,
                    name = InteractionText.NormalizeDisplayName(name, 5, cfg.displayNameSuffixes)
                });
                _welcomeDueAt = now.AddSeconds(cfg.thanks.welcomeAggregationSeconds);
            }
        }

        private void Enqueue(string module, string text, int priority, TimeSpan ttl, string dedupeKey)
        {
            string value = (text ?? "").Trim();
            if (value.Length == 0) return;
            if (!IsLive()) return;
            var now = DateTime.Now;
            var message = new OutboundMessage
            {
                Module = module,
                Text = value,
                Priority = priority,
                CreatedAt = now,
                ExpiresAt = now + ttl,
                DedupeKey = string.IsNullOrWhiteSpace(dedupeKey) ? module + "|" + value : dedupeKey
            };
            lock (_queueLock)
            {
                if (_queue.Count >= QueueLimit)
                {
                    var victim = _queue.OrderByDescending(x => x.Priority).ThenBy(x => x.CreatedAt).FirstOrDefault();
                    if (victim != null && victim.Priority >= priority)
                    {
                        _queue.Remove(victim);
                        LogDrop(module, "queue_full");
                    }
                    else if (_queue.Count >= QueueLimit)
                    {
                        LogDrop(module, "queue_full");
                        return;
                    }
                }
                _queue.Add(message);
            }
            try { _queueSignal.Release(); } catch { }
        }

        private async Task QueueLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await _queueSignal.WaitAsync(ct).ConfigureAwait(false);
                    while (!ct.IsCancellationRequested)
                    {
                        OutboundMessage? message = null;
                        lock (_queueLock)
                        {
                            if (_queue.Count == 0) break;
                            message = _queue.OrderBy(x => x.Priority).ThenBy(x => x.CreatedAt).First();
                            _queue.Remove(message);
                        }
                        if (message == null) break;
                        if (message.ExpiresAt <= DateTime.Now)
                        {
                            LogDrop(message.Module, "expired");
                            continue;
                        }
                        if (!IsLive())
                        {
                            LogDrop(message.Module, "not_live");
                            continue;
                        }
                        if (!ModuleEnabled(message.Module))
                        {
                            LogDrop(message.Module, "module_off");
                            continue;
                        }
                        DateTime now = DateTime.Now;
                        int wait = (int)(_nextSendAt - now).TotalMilliseconds;
                        if (wait > 0) await Task.Delay(wait, ct).ConfigureAwait(false);
                        lock (_recentLock)
                        {
                            if (_recentSent.TryGetValue(message.DedupeKey, out var sentAt) &&
                                DateTime.Now - sentAt < TimeSpan.FromSeconds(8))
                            {
                                LogDrop(message.Module, "duplicate");
                                continue;
                            }
                        }

                        BiliSendResult result;
                        if (_dryRun)
                        {
                            result = new BiliSendResult { ok = true, code = 0, error = "" };
                        }
                        else
                        {
                            result = await BiliMessageSender.SendDanmakuAsync(
                                _getCookie(), _getRealRoomId(), _getShortRoomId(), message.Text, _config.maxDanmakuChars, ct).ConfigureAwait(false);
                        }
                        _nextSendAt = DateTime.Now.AddMilliseconds(result.ok ? SendIntervalMs : Math.Max(SendIntervalMs, 2500));
                        lock (_recentLock) _recentSent[message.DedupeKey] = DateTime.Now;
                        InteractionLog.Append(new InteractionLogEntry
                        {
                            module = message.Module,
                            action = _dryRun ? "dry_run" : (result.ok ? "sent" : "send_failed"),
                            ok = _dryRun ? true : result.ok,
                            error = result.error,
                            content = message.Text,
                            detail = _dryRun ? "dry-run (not sent)" : "code=" + result.code
                        }, _config.logDetailed);
                        if (!_dryRun && !result.ok)
                            _log($"[互动] 发送失败 ({message.Module}): {result.error}", ConsoleColor.Yellow);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _log("[互动] 发送队列异常: " + ex.Message, ConsoleColor.Yellow);
                    try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private async Task MaintenanceLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var now = DateTime.Now;
                    FlushWelcome(now);
                    Cleanup(now);
                    MaybeAnnounce(now);
                }
                catch (Exception ex)
                {
                    _log("[互动] 维护循环异常: " + ex.Message, ConsoleColor.Yellow);
                }
                try { await Task.Delay(250, ct).ConfigureAwait(false); } catch { break; }
            }
        }

        private void FlushWelcome(DateTime now)
        {
            List<NameEntry> batch;
            int total;
            var cfg = _config;
            lock (_stateLock)
            {
                if (_welcomeBuffer.Count == 0 || now < _welcomeDueAt) return;
                total = _welcomeBuffer.Count;
                batch = _welcomeBuffer.Take(Math.Max(1, cfg.thanks.maxNames)).ToList();
                _welcomeBuffer.Clear();
                _welcomeDueAt = DateTime.MaxValue;
            }
            if (!cfg.thanks.enabled || !IsLive()) return;
            string phrase = InteractionText.ChoosePhrase(cfg.thanks.welcomeDefault, cfg.thanks.welcomeCustom);
            string message = InteractionText.BuildBatchMessage(
                cfg.thanks.welcomeTemplate,
                batch.Select(x => x.name).ToList(),
                total,
                "{welc}",
                phrase,
                cfg.maxDanmakuChars,
                cfg.thanks.maxNames);
            if (message.Length == 0) return;
            Enqueue("welcome", message, 1, TimeSpan.FromSeconds(30), "welcome|" + message);
            LogQueued("welcome", "enter", "", string.Join("、", batch.Select(x => x.name)), message);
        }

        private void MaybeAnnounce(DateTime now)
        {
            var cfg = _config;
            if (!cfg.announcements.enabled)
            {
                if (_nextAnnouncementAt == DateTime.MinValue) _nextAnnouncementAt = now.AddMinutes(1);
                return;
            }
            if (!IsLive()) return;
            if (_nextAnnouncementAt == DateTime.MinValue || now >= _nextAnnouncementAt)
            {
                EnqueueAnnouncementNow(now);
                ScheduleNextAnnouncement(now);
            }
        }

        private bool EnqueueAnnouncementNow(DateTime now)
        {
            var cfg = _config;
            if (!cfg.announcements.enabled || !IsLive()) return false;
            var contents = cfg.announcements.contents;
            if (contents.Count == 0) return false;
            int index;
            if (cfg.announcements.randomMode && contents.Count > 1)
            {
                do { index = Random.Shared.Next(contents.Count); }
                while (contents[index] == _lastAnnouncement);
            }
            else
            {
                index = _announcementIndex % contents.Count;
                _announcementIndex = (index + 1) % contents.Count;
            }
            string text = InteractionText.FitMessage(contents[index], cfg.maxDanmakuChars);
            _lastAnnouncement = contents[index];
            if (text.Length > 0)
            {
                Enqueue("announcement", text, 2, TimeSpan.FromMinutes(2), "announcement|" + text);
                LogQueued("announcement", "timer", "", "", text);
            }
            return true;
        }

        private void ScheduleNextAnnouncement(DateTime now)
        {
            var cfg = _config;
            if (!cfg.announcements.enabled)
            {
                _nextAnnouncementAt = now.AddMinutes(1);
                return;
            }
            int baseMinutes = Math.Max(1, cfg.announcements.intervalMinutes);
            int range = Math.Max(0, cfg.announcements.randomRangeMinutes);
            int minutes = baseMinutes;
            if (cfg.announcements.randomMode)
            {
                int min = Math.Max(1, baseMinutes - range);
                int max = Math.Max(min, Math.Min(20, baseMinutes + range));
                minutes = Random.Shared.Next(min, max + 1);
            }
            _nextAnnouncementAt = now.AddMinutes(Math.Min(20, Math.Max(1, minutes)));
        }

        private void Cleanup(DateTime now)
        {
            lock (_stateLock)
            {
                foreach (var key in _welcomeLast.Where(x => now - x.Value > TimeSpan.FromHours(6)).Select(x => x.Key).ToList())
                    _welcomeLast.Remove(key);
            }
            lock (_recentLock)
            {
                foreach (var key in _recentSent.Where(x => now - x.Value > TimeSpan.FromSeconds(20)).Select(x => x.Key).ToList())
                    _recentSent.Remove(key);
            }
        }

        private void ResetSession()
        {
            lock (_stateLock)
            {
                _welcomeLast.Clear();
                _welcomeBuffer.Clear();
                _welcomeDueAt = DateTime.MaxValue;
            }
            ClearQueue("session_reset");
        }

        private void ClearRuntime()
        {
            lock (_stateLock)
            {
                _welcomeBuffer.Clear();
                _welcomeDueAt = DateTime.MaxValue;
            }
            ClearQueue("live_off");
        }

        private void ClearQueue(string reason)
        {
            int count;
            lock (_queueLock)
            {
                count = _queue.Count;
                _queue.Clear();
            }
            if (count > 0) LogDrop("queue", reason);
        }

        private bool ModuleEnabled(string module)
        {
            var cfg = _config;
            return module switch
            {
                "welcome" => cfg.thanks.enabled,
                "announcement" => cfg.announcements.enabled,
                _ => true
            };
        }

        private bool IsLive()
        {
            return _dryRun || _getLiveStatus() == 1;
        }

        private void ResetSimulationState()
        {
            ResetSession();
            lock (_recentLock) _recentSent.Clear();
            _announcementIndex = 0;
            _lastAnnouncement = "";
            ScheduleNextAnnouncement(DateTime.Now);
        }

        private bool IsSelf(string uid)
        {
            long self = _getSelfUid();
            return self > 0 && string.Equals(uid, self.ToString(), StringComparison.Ordinal);
        }

        private object BuildStatusObject()
        {
            var cfg = _config;
            int queueCount;
            lock (_queueLock) queueCount = _queue.Count;
            int welcomeBuffered;
            lock (_stateLock) welcomeBuffered = _welcomeBuffer.Count;
            return new
            {
                live = IsLive(),
                actualLive = _getLiveStatus() == 1,
                dryRun = _dryRun,
                welcomeBuffered,
                liveStatus = _getLiveStatus(),
                welcomeEnabled = cfg.thanks.enabled,
                announcementsEnabled = cfg.announcements.enabled,
                queueCount,
                nextAnnouncement = _nextAnnouncementAt == DateTime.MinValue ? "" : _nextAnnouncementAt.ToString("yyyy-MM-dd HH:mm:ss"),
                logDetailed = cfg.logDetailed
            };
        }

        private InteractionConfig SnapshotConfig()
        {
            lock (_configLock)
            {
                return JsonConvert.DeserializeObject<InteractionConfig>(JsonConvert.SerializeObject(_config)) ?? InteractionConfig.CreateDefault();
            }
        }

        private InteractionConfig LoadConfig()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    var parsed = JsonConvert.DeserializeObject<InteractionConfig>(File.ReadAllText(_configPath));
                    if (parsed != null) return parsed.Normalize();
                }
            }
            catch (Exception ex)
            {
                _log("[互动] 读取配置失败: " + ex.Message, ConsoleColor.Yellow);
            }
            var cfg = InteractionConfig.CreateDefault();
            try { SaveConfig(cfg); } catch { }
            return cfg;
        }

        private void SaveConfig(InteractionConfig cfg)
        {
            string json = JsonConvert.SerializeObject(cfg.Normalize(), Formatting.Indented);
            File.WriteAllText(_configPath, json, new UTF8Encoding(false));
        }

        private static string GetStr(JObject? obj, string key)
        {
            var token = obj?[key];
            if (token == null || token.Type == JTokenType.Null) return "";
            return token.Type == JTokenType.String ? token.Value<string>() ?? "" : token.ToString();
        }

        private static int GetInt(JObject? obj, string key, int fallback)
        {
            var token = obj?[key];
            if (token == null) return fallback;
            return int.TryParse(token.ToString(), out int value) ? value : fallback;
        }

        private static string BuildInteractWord(long uid, string name, int msgType, long timestamp)
        {
            return new JObject
            {
                ["cmd"] = "INTERACT_WORD",
                ["data"] = new JObject
                {
                    ["uid"] = uid,
                    ["uname"] = name,
                    ["msg_type"] = msgType,
                    ["timestamp"] = timestamp
                }
            }.ToString(Formatting.None);
        }

        private void LogQueued(string module, string evt, string uid, string user, string text)
        {
            InteractionLog.Append(new InteractionLogEntry
            {
                module = module,
                @event = evt,
                uid = uid,
                user = user,
                action = "queued",
                ok = true,
                content = text
            }, _config.logDetailed);
        }

        private void LogDrop(string module, string reason)
        {
            InteractionLog.Append(new InteractionLogEntry
            {
                module = module,
                action = "dropped",
                filtered = true,
                reason = reason,
                ok = false
            }, _config.logDetailed);
        }

        private sealed class OutboundMessage
        {
            public string Module = "";
            public string Text = "";
            public int Priority;
            public DateTime CreatedAt;
            public DateTime ExpiresAt;
            public string DedupeKey = "";
        }

        private sealed class NameEntry
        {
            public string uid = "";
            public string name = "";
        }
    }
}
