using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace BiliNetEaseIntegratedApp
{
    internal sealed class LlmResult
    {
        public bool ok { get; set; }
        public string content { get; set; } = "";
        public string error { get; set; } = "";
        public long inputTokens { get; set; }
        public long outputTokens { get; set; }
        public double costCny { get; set; }
        public long latencyMs { get; set; }
        public bool estimatedUsage { get; set; }
    }

    internal sealed class LlmClient
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        public async Task<LlmResult> ChatAsync(AiChatConfig cfg, string systemPrompt, string userPrompt, int maxTokens, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            string apiKey = SecretStore.Unprotect(cfg.apiKeyProtected);
            if (string.IsNullOrWhiteSpace(apiKey))
                return Fail("missing_api_key", sw);
            if (string.IsNullOrWhiteSpace(cfg.baseUrl))
                return Fail("missing_base_url", sw);

            string endpoint = BuildEndpoint(cfg.baseUrl);
            var body = new Dictionary<string, object?>
            {
                ["model"] = cfg.model,
                ["messages"] = new object[]
                {
                    new { role = "system", content = systemPrompt ?? "" },
                    new { role = "user", content = userPrompt ?? "" }
                },
                ["max_tokens"] = Math.Max(20, maxTokens),
                ["temperature"] = cfg.temperature,
                ["top_p"] = 0.9,
                ["stream"] = false
            };
            if (string.Equals(cfg.provider, "deepseek", StringComparison.OrdinalIgnoreCase))
            {
                body["thinking"] = new { type = "disabled" };
                body["reasoning_effort"] = "low";
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("User-Agent", "BiliNCM-Deck/" + (typeof(LlmClient).Assembly.GetName().Version?.ToString(3) ?? "1.1.3"));
            ApplyCustomHeaders(request, cfg.headersJson);
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, cfg.timeoutSeconds)));

            try
            {
                using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                string text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                sw.Stop();
                if (!response.IsSuccessStatusCode)
                    return Fail("http_" + (int)response.StatusCode + ":" + Shorten(text, 180), sw);

                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                string content = "";
                if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                {
                    var choice = choices[0];
                    if (choice.TryGetProperty("message", out var message))
                    {
                        if (message.TryGetProperty("content", out var contentElement))
                        {
                            if (contentElement.ValueKind == JsonValueKind.String)
                                content = contentElement.GetString() ?? "";
                            else if (contentElement.ValueKind == JsonValueKind.Array)
                            {
                                // A few OpenAI-compatible providers return content parts.
                                var parts = new List<string>();
                                foreach (var part in contentElement.EnumerateArray())
                                {
                                    if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                                        parts.Add(t.GetString() ?? "");
                                }
                                content = string.Join("", parts);
                            }
                        }
                    }
                }

                long inputTokens = 0, outputTokens = 0;
                bool estimated = false;
                if (root.TryGetProperty("usage", out var usage))
                {
                    if (usage.TryGetProperty("prompt_tokens", out var p) && p.ValueKind == JsonValueKind.Number) inputTokens = p.GetInt64();
                    if (usage.TryGetProperty("completion_tokens", out var c) && c.ValueKind == JsonValueKind.Number) outputTokens = c.GetInt64();
                }
                if (inputTokens <= 0 && outputTokens <= 0)
                {
                    estimated = true;
                    inputTokens = EstimateTokens(systemPrompt + "\n" + userPrompt);
                    outputTokens = EstimateTokens(content);
                }

                var result = new LlmResult
                {
                    ok = content.Length > 0,
                    content = content,
                    inputTokens = inputTokens,
                    outputTokens = outputTokens,
                    latencyMs = sw.ElapsedMilliseconds,
                    estimatedUsage = estimated,
                    error = content.Length > 0 ? "" : "empty_content"
                };
                result.costCny = ComputeCost(cfg, inputTokens, outputTokens);
                return result;
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                return Fail(ct.IsCancellationRequested ? "cancelled" : "timeout", sw);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return Fail("request_failed:" + ex.GetType().Name, sw);
            }
        }

        public async Task<LlmResult> TestAsync(AiChatConfig cfg, CancellationToken ct)
        {
            const string system = "你是直播间 AI 聊天助手。只输出一句自然、口语化的中文回答，正文不超过 30 个字符，包含标点。不要换行、不要 Markdown、不要解释。";
            return await ChatAsync(cfg, system, "你好，请用一句话介绍你自己。", 80, ct).ConfigureAwait(false);
        }

        public static string BuildEndpoint(string baseUrl)
        {
            string value = (baseUrl ?? "").Trim().TrimEnd('/');
            if (value.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return value;
            return value + "/chat/completions";
        }

        public static double ComputeCost(AiChatConfig cfg, long inputTokens, long outputTokens)
        {
            double input = inputTokens / 1_000_000.0 * Math.Max(0, cfg.priceInputPerMillion);
            double output = outputTokens / 1_000_000.0 * Math.Max(0, cfg.priceOutputPerMillion);
            double total = input + output;
            if (!string.Equals(cfg.priceCurrency, "CNY", StringComparison.OrdinalIgnoreCase))
                total *= cfg.usdToCny > 0 ? cfg.usdToCny : 7.2;
            return Math.Round(total, 6);
        }

        private static long EstimateTokens(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            // Conservative estimate for Chinese-heavy chat; usage is preferred.
            return Math.Max(1, (long)Math.Ceiling(text.Length * 1.1));
        }

        private static void ApplyCustomHeaders(HttpRequestMessage request, string headersJson)
        {
            if (string.IsNullOrWhiteSpace(headersJson)) return;
            try
            {
                var obj = JObject.Parse(headersJson);
                foreach (var property in obj.Properties())
                {
                    string name = property.Name;
                    string value = property.Value?.ToString() ?? "";
                    if (name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                        continue;
                    request.Headers.TryAddWithoutValidation(name, value);
                }
            }
            catch { }
        }

        private static LlmResult Fail(string error, Stopwatch sw)
        {
            sw.Stop();
            return new LlmResult { ok = false, error = error, latencyMs = sw.ElapsedMilliseconds };
        }

        private static string Shorten(string value, int max)
        {
            string text = (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length <= max ? text : text.Substring(0, max);
        }
    }
}
