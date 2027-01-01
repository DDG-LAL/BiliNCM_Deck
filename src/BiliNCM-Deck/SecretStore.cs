using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BiliNetEaseIntegratedApp
{
    /// <summary>
    /// Small Windows DPAPI wrapper for the LLM API key. The key is never
    /// returned by the local HTTP API and never written to logs.
    /// </summary>
    internal static class SecretStore
    {
        private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BiliNCM.Deck.Interactions.v1");

        [StructLayout(LayoutKind.Sequential)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(plainText);
                var input = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
                var entropy = new DATA_BLOB { cbData = Entropy.Length, pbData = Marshal.AllocHGlobal(Entropy.Length) };
                try
                {
                    Marshal.Copy(data, 0, input.pbData, data.Length);
                    Marshal.Copy(Entropy, 0, entropy.pbData, Entropy.Length);
                    if (!CryptProtectData(ref input, "BiliNCM Deck interaction API key", ref entropy, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out DATA_BLOB output))
                        return "";
                    try
                    {
                        byte[] packed = new byte[output.cbData];
                        Marshal.Copy(output.pbData, packed, 0, packed.Length);
                        return Convert.ToBase64String(packed);
                    }
                    finally { LocalFree(output.pbData); }
                }
                finally
                {
                    Marshal.FreeHGlobal(input.pbData);
                    Marshal.FreeHGlobal(entropy.pbData);
                }
            }
            catch { return ""; }
        }

        public static string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText)) return "";
            try
            {
                byte[] data = Convert.FromBase64String(protectedText);
                var input = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
                var entropy = new DATA_BLOB { cbData = Entropy.Length, pbData = Marshal.AllocHGlobal(Entropy.Length) };
                try
                {
                    Marshal.Copy(data, 0, input.pbData, data.Length);
                    Marshal.Copy(Entropy, 0, entropy.pbData, Entropy.Length);
                    if (!CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out DATA_BLOB output))
                        return "";
                    try
                    {
                        byte[] plain = new byte[output.cbData];
                        Marshal.Copy(output.pbData, plain, 0, plain.Length);
                        return Encoding.UTF8.GetString(plain);
                    }
                    finally { LocalFree(output.pbData); }
                }
                finally
                {
                    Marshal.FreeHGlobal(input.pbData);
                    Marshal.FreeHGlobal(entropy.pbData);
                }
            }
            catch { return ""; }
        }
    }
}
