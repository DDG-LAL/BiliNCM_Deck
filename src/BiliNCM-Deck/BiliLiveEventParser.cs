using System;
using System.Text;
using System.Text.Json;

namespace BiliNetEaseIntegratedApp
{
    internal sealed class BiliInteractInfo
    {
        public string uid { get; set; } = "";
        public string uname { get; set; } = "";
        public int msgType { get; set; }
        public long timestamp { get; set; }
    }

    /// <summary>
    /// Parses Bilibili live interaction events. Bilibili replaced the old
    /// INTERACT_WORD JSON event with INTERACT_WORD_V2, whose data.pb field is a
    /// base64 encoded protobuf message.
    /// </summary>
    internal static class BiliLiveEventParser
    {
        public static bool TryParseInteractWordV2(string json, out BiliInteractInfo info)
        {
            info = new BiliInteractInfo();
            try
            {
                using var doc = JsonDocument.Parse(json ?? "");
                return TryParseInteractWordV2(doc.RootElement, out info);
            }
            catch
            {
                return false;
            }
        }

        public static bool TryParseInteractWordV2(JsonElement root, out BiliInteractInfo info)
        {
            info = new BiliInteractInfo();
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("cmd", out var cmd) || !string.Equals(cmd.GetString(), "INTERACT_WORD_V2", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return false;

            if (data.TryGetProperty("pb", out var pb) && pb.ValueKind == JsonValueKind.String)
            {
                string encoded = (pb.GetString() ?? "").Trim();
                if (encoded.Length == 0) return false;
                encoded = encoded.Replace('-', '+').Replace('_', '/');
                int mod = encoded.Length % 4;
                if (mod == 2) encoded += "==";
                else if (mod == 3) encoded += "=";
                else if (mod != 0) return false;
                byte[] bytes;
                try { bytes = Convert.FromBase64String(encoded); }
                catch { return false; }
                return TryDecodeInteractWordPb(bytes, out info);
            }

            // Defensive fallback for gateways that expose direct fields.
            if (data.TryGetProperty("msg_type", out var msgType) && msgType.ValueKind == JsonValueKind.Number &&
                data.TryGetProperty("uid", out var uid) && data.TryGetProperty("uname", out var uname))
            {
                info.uid = uid.ValueKind == JsonValueKind.Number ? uid.GetInt64().ToString() : uid.ToString().Trim('"');
                info.uname = uname.GetString() ?? "";
                info.msgType = msgType.GetInt32();
                if (data.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.Number)
                    info.timestamp = ts.GetInt64();
                return info.msgType > 0 && (info.uid.Length > 0 || info.uname.Length > 0);
            }

            return false;
        }

        private static bool TryDecodeInteractWordPb(byte[] data, out BiliInteractInfo info)
        {
            info = new BiliInteractInfo();
            int pos = 0;
            while (pos < data.Length)
            {
                if (!TryReadVarint(data, ref pos, out ulong key)) return false;
                int field = (int)(key >> 3);
                int wire = (int)(key & 0x7);
                switch (wire)
                {
                    case 0:
                        if (!TryReadVarint(data, ref pos, out ulong value)) return false;
                        if (field == 1) info.uid = value.ToString();
                        else if (field == 5) info.msgType = (int)value;
                        else if (field == 7) info.timestamp = (long)value;
                        break;
                    case 1:
                        if (pos + 8 > data.Length) return false;
                        pos += 8;
                        break;
                    case 2:
                        if (!TryReadVarint(data, ref pos, out ulong length) || length > (ulong)(data.Length - pos)) return false;
                        int len = (int)length;
                        if (field == 2) info.uname = Encoding.UTF8.GetString(data, pos, len);
                        pos += len;
                        break;
                    case 5:
                        if (pos + 4 > data.Length) return false;
                        pos += 4;
                        break;
                    default:
                        return false;
                }
            }
            return info.msgType > 0 && (info.uid.Length > 0 || info.uname.Length > 0);
        }

        private static bool TryReadVarint(byte[] data, ref int pos, out ulong value)
        {
            value = 0;
            int shift = 0;
            while (pos < data.Length && shift <= 63)
            {
                byte b = data[pos++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
                shift += 7;
            }
            return false;
        }
    }
}
