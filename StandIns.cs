using System.Reflection;
using System.Text.Json.Nodes;
using Foundation;
using Security;

// Small iPhone versions of desktop classes, with the same names, so the shared files can use them without knowing. The ones the Android app uses too are in its Parts.cs.

namespace Cord.App
{
    /// <summary>client.config.json is built into the app; phone.config.json's name and server win over it.</summary>
    public static class PhoneConfig
    {
        private static readonly Dictionary<string, string> Built = typeof(PhoneConfig).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.Last().Value ?? "");
        public static string Name => Built.GetValueOrDefault("AppName", "") is { Length: > 0 } n ? n : "PlatMO";
        public static string Read()
        {
            using var s = new StreamReader(typeof(PhoneConfig).Assembly.GetManifestResourceStream("Cord.client.config.json")!);
            var j = JsonNode.Parse(s.ReadToEnd(), documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
            j["name"] = Name;
            if (Built.GetValueOrDefault("Server", "") is { Length: > 0 } server)
            {
                var d = j["desktop"] as JsonObject ?? new JsonObject(); if (d.Parent == null) j["desktop"] = d;
                d["defaultServer"] = server; d["lockServer"] = Built.GetValueOrDefault("LockServer") == "true";
            }
            return j.ToJsonString();
        }
    }

    /// <summary>iOS doesn't let one app touch another, so an iPhone can't be controlled. It can control others (ControlPage).</summary>
    public static class PhoneTouch
    {
        public static bool Ready => false; public static Cord.Media.IInputSink? One => null;
        public static Task<bool> Ask(string who) => Task.FromResult(false);
        public static void Attach(VoiceSession v, Func<int, string> name) { }
    }

    /// <summary>Reads the head of a .wav file.</summary>
    internal static class Wavs
    {
        /// <summary>Where the samples begin, or -1.</summary>
        public static int Data(byte[] w, out int rate, out int channels, out int bits)
        {
            rate = 0; channels = 1; bits = 16;
            for (var at = 12; at + 8 <= w.Length;)
            {
                var id = System.Text.Encoding.ASCII.GetString(w, at, 4); var n = BitConverter.ToInt32(w, at + 4); if (n < 0) return -1;
                if (id == "fmt " && at + 24 <= w.Length) { channels = BitConverter.ToInt16(w, at + 10); rate = BitConverter.ToInt32(w, at + 12); bits = BitConverter.ToInt16(w, at + 22); }
                if (id == "data") return at + 8;
                at += 8 + n + (n & 1);
            }
            return -1;
        }
    }
}

namespace Cord.App.Ui
{
    /// <summary>Android and Windows can hide a view-once message from screenshots. An iPhone has no way to do that, and the page doesn't say it does.</summary>
    public static class NoCapture { public static bool Begin(object? w) => false; public static void End(object? w) { } }
}

namespace System.Security.Cryptography
{
    public enum DataProtectionScope { CurrentUser }
    /// <summary>
    /// What Windows does with DPAPI, done with the iPhone's keychain: the login and the keys for encrypted messages are locked with a key
    /// that never leaves this phone. First byte 1: locked. 0: the keychain failed, so only iOS's own app folder protects it.
    /// </summary>
    public static class ProtectedData
    {
        private static byte[]? _key; private static readonly object Gate = new();
        private static SecRecord Find() => new(SecKind.GenericPassword) { Service = "platmo", Account = "device" };
        private static byte[] Key()
        {
            lock (Gate)
            {
                if (_key != null) return _key;
                using (var q = Find()) { var d = SecKeyChain.QueryAsData(q, false, out var s); if (s == SecStatusCode.Success && d?.Length == 32) return _key = d.ToArray(); if (s is not (SecStatusCode.ItemNotFound or SecStatusCode.Success)) throw new CryptographicException("keychain: " + s); }
                var k = RandomNumberGenerator.GetBytes(32); using var n = Find(); n.Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly; n.ValueData = NSData.FromArray(k);
                var r = SecKeyChain.Add(n); if (r != SecStatusCode.Success) throw new CryptographicException("keychain: " + r); return _key = k;
            }
        }
        public static byte[] Protect(byte[] b, byte[]? extra, DataProtectionScope s)
        {
            try
            {
                using var a = new AesGcm(Key(), 16); var o = new byte[1 + 12 + 16 + b.Length]; o[0] = 1; RandomNumberGenerator.Fill(o.AsSpan(1, 12));
                a.Encrypt(o.AsSpan(1, 12), b, o.AsSpan(29), o.AsSpan(13, 16), extra); return o;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Cord.App.Log.Voice("key store: " + e.Message); return new byte[] { 0 }.Concat(b).ToArray(); }
        }
        public static byte[] Unprotect(byte[] b, byte[]? extra, DataProtectionScope s)
        {
            if (b[0] == 0) return b[1..]; if (b.Length < 29) throw new CryptographicException("too short");
            using var a = new AesGcm(Key(), 16); var o = new byte[b.Length - 29]; a.Decrypt(b.AsSpan(1, 12), b.AsSpan(29), b.AsSpan(13, 16), o, extra); return o;
        }
    }
}
