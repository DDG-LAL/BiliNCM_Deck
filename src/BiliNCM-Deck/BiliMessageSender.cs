using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BiliNetEaseIntegratedApp
{
    internal sealed class BiliSendResult
    {
        public bool ok { get; set; }
        public int code { get; set; }
        public string error { get; set; } = "";
    }

    internal static class BiliMessageSender
    {
        private const string SendUrl = "https://api.live.bilibili.com/msg/send";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        public static async Task<BiliSendResult> SendDanmakuAsync(string cookie, long realRoomId, long shortRoomId, string message, int maxChars, CancellationToken ct)
        {
            string text = InteractionText.TruncateToLength((message ?? "").Trim(), Math.Max(1, maxChars)).Trim();
            if (text.Length == 0) return new BiliSendResult { ok = false, error = "empty_message" };
            if (realRoomId <= 0) return new BiliSendResult { ok = false, error = "room_missing" };

            string csrf = GetCookieValue(cookie, "bili_jct");
            if (string.IsNullOrWhiteSpace(csrf)) return new BiliSendResult { ok = false, error = "bili_jct_missing" };

            var form = new Dictionary<string, string>
            {
                ["color"] = "16777215",
                ["fontsize"] = "25",
                ["mode"] = "1",
                ["msg"] = text,
                ["roomid"] = realRoomId.ToString(),
                ["csrf"] = csrf,
                ["csrf_token"] = csrf,
                ["rnd"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
                ["bubble"] = "0"
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, SendUrl);
            request.Headers.TryAddWithoutValidation("Cookie", cookie ?? "");
            request.Headers.TryAddWithoutValidation("Referer", "https://live.bilibili.com/" + (shortRoomId > 0 ? shortRoomId : realRoomId));
            request.Headers.TryAddWithoutValidation("Origin", "https://live.bilibili.com");
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
            request.Content = new FormUrlEncodedContent(form);

            try
            {
                using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                int code = -1;
                string error = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number)
                        code = codeEl.GetInt32();
                    if (doc.RootElement.TryGetProperty("message", out var msgEl))
                        error = msgEl.GetString() ?? "";
                    else if (doc.RootElement.TryGetProperty("msg", out var msg2))
                        error = msg2.GetString() ?? "";
                }
                catch { error = "invalid_response"; }

                if (!response.IsSuccessStatusCode)
                    return new BiliSendResult { ok = false, code = code, error = "http_" + (int)response.StatusCode + (error.Length > 0 ? ":" + error : "") };
                if (code == 0)
                    return new BiliSendResult { ok = true, code = 0, error = "" };
                return new BiliSendResult { ok = false, code = code, error = error.Length > 0 ? error : "send_failed" };
            }
            catch (OperationCanceledException)
            {
                return new BiliSendResult { ok = false, error = "timeout" };
            }
            catch (Exception ex)
            {
                return new BiliSendResult { ok = false, error = "request_failed:" + ex.GetType().Name };
            }
        }

        private static string GetCookieValue(string cookie, string name)
        {
            foreach (string part in (cookie ?? "").Split(';'))
            {
                string item = part.Trim();
                int eq = item.IndexOf('=');
                if (eq <= 0) continue;
                if (item.Substring(0, eq).Equals(name, StringComparison.OrdinalIgnoreCase))
                    return item.Substring(eq + 1);
            }
            return "";
        }
    }
}
