using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace FgoTwChaldeaExporter
{
    internal static class DerEncoder
    {
        public static byte[] Tag(byte tag, byte[] content)
        {
            List<byte> res = new List<byte>(content.Length + 6);
            res.Add(tag);
            int len = content.Length;
            if (len < 0x80)
            {
                res.Add((byte)len);
            }
            else if (len <= 0xFF)
            {
                res.Add(0x81);
                res.Add((byte)len);
            }
            else if (len <= 0xFFFF)
            {
                res.Add(0x82);
                res.Add((byte)((len >> 8) & 0xFF));
                res.Add((byte)(len & 0xFF));
            }
            else
            {
                res.Add(0x83);
                res.Add((byte)((len >> 16) & 0xFF));
                res.Add((byte)((len >> 8) & 0xFF));
                res.Add((byte)(len & 0xFF));
            }
            res.AddRange(content);
            return res.ToArray();
        }

        public static byte[] Seq(params byte[][] items) { return Tag(0x30, Concat(items)); }
        public static byte[] Set(params byte[][] items) { return Tag(0x31, Concat(items)); }
        public static byte[] Explicit(int num, byte[] inner) { return Tag((byte)(0xA0 | num), inner); }
        public static byte[] Implicit(int num, byte[] content) { return Tag((byte)(0x80 | num), content); }
        public static byte[] OctetString(byte[] data) { return Tag(0x04, data); }
        public static byte[] Null() { return new byte[] { 0x05, 0x00 }; }
        public static byte[] Bool(bool v) { return new byte[] { 0x01, 0x01, v ? (byte)0xFF : (byte)0x00 }; }
        public static byte[] Utf8String(string s) { return Tag(0x0C, Encoding.UTF8.GetBytes(s)); }

        public static byte[] BitString(byte[] data)
        {
            byte[] buf = new byte[data.Length + 1];
            buf[0] = 0;
            Buffer.BlockCopy(data, 0, buf, 1, data.Length);
            return Tag(0x03, buf);
        }

        public static byte[] BitStringWithUnused(byte[] data, byte unusedBits)
        {
            byte[] buf = new byte[data.Length + 1];
            buf[0] = unusedBits;
            Buffer.BlockCopy(data, 0, buf, 1, data.Length);
            return Tag(0x03, buf);
        }

        public static byte[] IntegerUnsigned(byte[] bigEndianUnsigned)
        {
            int offset = 0;
            while (offset < bigEndianUnsigned.Length - 1 && bigEndianUnsigned[offset] == 0) offset++;
            int len = bigEndianUnsigned.Length - offset;
            bool needPad = (bigEndianUnsigned[offset] & 0x80) != 0;
            byte[] buf = new byte[len + (needPad ? 1 : 0)];
            Buffer.BlockCopy(bigEndianUnsigned, offset, buf, needPad ? 1 : 0, len);
            return Tag(0x02, buf);
        }

        public static byte[] IntegerInt(int val)
        {
            if (val == 0) return new byte[] { 0x02, 0x01, 0x00 };
            List<byte> bytes = new List<byte>();
            uint u = (uint)val;
            while (u > 0)
            {
                bytes.Insert(0, (byte)(u & 0xFF));
                u >>= 8;
            }
            return IntegerUnsigned(bytes.ToArray());
        }

        public static byte[] Oid(string oidStr)
        {
            string[] parts = oidStr.Split('.');
            List<byte> body = new List<byte>();
            int first = int.Parse(parts[0]);
            int second = int.Parse(parts[1]);
            body.Add((byte)(first * 40 + second));
            for (int i = 2; i < parts.Length; i++)
            {
                ulong v = ulong.Parse(parts[i]);
                List<byte> enc = new List<byte>();
                enc.Add((byte)(v & 0x7F));
                v >>= 7;
                while (v > 0)
                {
                    enc.Insert(0, (byte)((v & 0x7F) | 0x80));
                    v >>= 7;
                }
                body.AddRange(enc);
            }
            return Tag(0x06, body.ToArray());
        }

        public static byte[] UtcTime(DateTime utc)
        {
            string s = utc.ToUniversalTime().ToString("yyMMddHHmmss") + "Z";
            return Tag(0x17, Encoding.ASCII.GetBytes(s));
        }

        public static byte[] Concat(params byte[][] arrays)
        {
            int total = 0;
            for (int i = 0; i < arrays.Length; i++) total += arrays[i].Length;
            byte[] res = new byte[total];
            int pos = 0;
            for (int i = 0; i < arrays.Length; i++)
            {
                Buffer.BlockCopy(arrays[i], 0, res, pos, arrays[i].Length);
                pos += arrays[i].Length;
            }
            return res;
        }
    }

    public sealed class EphemeralCaAuthority : IDisposable
    {
        private static readonly RNGCryptoServiceProvider Rng = new RNGCryptoServiceProvider();

        private readonly object _lock = new object();
        private readonly Dictionary<string, X509Certificate2> _leafCache = new Dictionary<string, X509Certificate2>(StringComparer.OrdinalIgnoreCase);
        private RSACryptoServiceProvider _caKey;
        private X509Certificate2 _rootCert;
        private byte[] _caSubjectDer;
        private byte[] _caSki;
        private bool _disposed;

        public X509Certificate2 RootCertificate { get { return _rootCert; } }
        public string AndroidCertHash { get; private set; }
        public string AndroidCertFileName { get { return AndroidCertHash + ".0"; } }

        public EphemeralCaAuthority()
        {
            // Pure in-memory ephemeral RSA-2048 Root CA: never persisted to disk or Windows key containers.
            CspParameters csp = new CspParameters(24); // PROV_RSA_AES
            csp.KeyNumber = (int)KeyNumber.Exchange;
            csp.Flags = CspProviderFlags.NoPrompt;
            _caKey = new RSACryptoServiceProvider(2048, csp);
            _caKey.PersistKeyInCsp = false;

            string sessionTag = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
            _caSubjectDer = BuildName("FGOChaldeaSync Ephemeral CA (" + sessionTag + ")", "FGOChaldeaSync");
            byte[] spki = BuildSubjectPublicKeyInfo(_caKey, out _caSki);

            // Validity: NotBefore = UtcNow - 2 days (clock skew safety), NotAfter = UtcNow + 7 days (short-lived)
            DateTime notBefore = DateTime.UtcNow.AddDays(-2);
            DateTime notAfter = DateTime.UtcNow.AddDays(7);
            byte[] sigAlg = DerEncoder.Seq(DerEncoder.Oid("1.2.840.113549.1.1.11"), DerEncoder.Null());

            byte[] extBc = DerEncoder.Seq(
                DerEncoder.Oid("2.5.29.19"),
                DerEncoder.Bool(true),
                DerEncoder.OctetString(DerEncoder.Seq(DerEncoder.Bool(true))));
            byte[] extKu = DerEncoder.Seq(
                DerEncoder.Oid("2.5.29.15"),
                DerEncoder.Bool(true),
                DerEncoder.OctetString(DerEncoder.BitStringWithUnused(new byte[] { 0x06 }, 1)));
            byte[] extSki = DerEncoder.Seq(
                DerEncoder.Oid("2.5.29.14"),
                DerEncoder.OctetString(DerEncoder.OctetString(_caSki)));

            byte[] extensions = DerEncoder.Explicit(3, DerEncoder.Seq(extBc, extKu, extSki));
            byte[] tbs = DerEncoder.Seq(
                DerEncoder.Explicit(0, DerEncoder.IntegerInt(2)),
                DerEncoder.IntegerUnsigned(RandomSerial()),
                sigAlg,
                _caSubjectDer,
                DerEncoder.Seq(DerEncoder.UtcTime(notBefore), DerEncoder.UtcTime(notAfter)),
                _caSubjectDer,
                spki,
                extensions);

            byte[] sig = _caKey.SignData(tbs, new SHA256CryptoServiceProvider());
            byte[] certDer = DerEncoder.Seq(tbs, sigAlg, DerEncoder.BitString(sig));
            _rootCert = new X509Certificate2(certDer);

            using (MD5 md5 = MD5.Create())
            {
                byte[] h = md5.ComputeHash(_rootCert.SubjectName.RawData);
                AndroidCertHash = string.Format("{0:x2}{1:x2}{2:x2}{3:x2}", h[3], h[2], h[1], h[0]);
            }
        }

        public string ExportRootCertPem()
        {
            byte[] raw;
            lock (_lock)
            {
                if (_disposed || _rootCert == null) throw new ObjectDisposedException("EphemeralCaAuthority");
                raw = _rootCert.RawData;
            }
            string b64 = Convert.ToBase64String(raw);
            StringBuilder sb = new StringBuilder();
            sb.Append("-----BEGIN CERTIFICATE-----\n");
            for (int i = 0; i < b64.Length; i += 64)
            {
                int len = Math.Min(64, b64.Length - i);
                sb.Append(b64, i, len);
                sb.Append('\n');
            }
            sb.Append("-----END CERTIFICATE-----\n");
            return sb.ToString();
        }

        public string ExportRootCertPemToTempFile()
        {
            string pem = ExportRootCertPem();
            string path = Path.Combine(Path.GetTempPath(), "fgo_ephemeral_ca_" + AndroidCertHash + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".crt");
            File.WriteAllText(path, pem, new UTF8Encoding(false));
            return path;
        }

        public X509Certificate2 GetOrCreateLeafCert(string hostName)
        {
            if (string.IsNullOrEmpty(hostName)) throw new ArgumentNullException("hostName");
            string key = hostName.Trim().ToLowerInvariant();

            // Thread-safe per-host cache (prevents concurrent RSA generation race during game startup burst)
            lock (_lock)
            {
                if (_disposed) throw new ObjectDisposedException("EphemeralCaAuthority");

                X509Certificate2 existing;
                if (_leafCache.TryGetValue(key, out existing))
                {
                    return existing;
                }

                X509Certificate2 created = CreateLeafCertLocked(key);
                _leafCache[key] = created;
                return created;
            }
        }

        private X509Certificate2 CreateLeafCertLocked(string hostName)
        {
            CngKeyCreationParameters p = new CngKeyCreationParameters();
            p.ExportPolicy = CngExportPolicies.AllowPlaintextExport;
            p.KeyUsage = CngKeyUsages.AllUsages;
            p.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));

            using (CngKey cngKey = CngKey.Create(CngAlgorithm.Rsa, null, p))
            using (RSACng leafRsa = new RSACng(cngKey))
            {
                byte[] subjectDer = BuildName(hostName, null);
                byte[] leafSki;
                byte[] spki = BuildSubjectPublicKeyInfo(leafRsa, out leafSki);

                DateTime notBefore = DateTime.UtcNow.AddDays(-2);
                DateTime notAfter = DateTime.UtcNow.AddDays(7);
                byte[] sigAlg = DerEncoder.Seq(DerEncoder.Oid("1.2.840.113549.1.1.11"), DerEncoder.Null());

                byte[] extBc = DerEncoder.Seq(
                    DerEncoder.Oid("2.5.29.19"),
                    DerEncoder.Bool(true),
                    DerEncoder.OctetString(DerEncoder.Seq()));
                byte[] extKu = DerEncoder.Seq(
                    DerEncoder.Oid("2.5.29.15"),
                    DerEncoder.Bool(true),
                    DerEncoder.OctetString(DerEncoder.BitStringWithUnused(new byte[] { 0xA0 }, 5)));
                byte[] extEku = DerEncoder.Seq(
                    DerEncoder.Oid("2.5.29.37"),
                    DerEncoder.OctetString(DerEncoder.Seq(DerEncoder.Oid("1.3.6.1.5.5.7.3.1"))));
                IPAddress ip;
                byte[] sanItem = IPAddress.TryParse(hostName, out ip)
                    ? DerEncoder.Implicit(7, ip.GetAddressBytes())
                    : DerEncoder.Implicit(2, Encoding.ASCII.GetBytes(hostName));
                byte[] extSan = DerEncoder.Seq(
                    DerEncoder.Oid("2.5.29.17"),
                    DerEncoder.OctetString(DerEncoder.Seq(sanItem)));
                byte[] extAki = DerEncoder.Seq(
                    DerEncoder.Oid("2.5.29.35"),
                    DerEncoder.OctetString(DerEncoder.Seq(DerEncoder.Implicit(0, _caSki))));

                byte[] extensions = DerEncoder.Explicit(3, DerEncoder.Seq(extBc, extKu, extEku, extSan, extAki));
                byte[] tbs = DerEncoder.Seq(
                    DerEncoder.Explicit(0, DerEncoder.IntegerInt(2)),
                    DerEncoder.IntegerUnsigned(RandomSerial()),
                    sigAlg,
                    _caSubjectDer,
                    DerEncoder.Seq(DerEncoder.UtcTime(notBefore), DerEncoder.UtcTime(notAfter)),
                    subjectDer,
                    spki,
                    extensions);

                byte[] sig = _caKey.SignData(tbs, new SHA256CryptoServiceProvider());
                byte[] certDer = DerEncoder.Seq(tbs, sigAlg, DerEncoder.BitString(sig));

                using (X509Certificate2 pubCert = new X509Certificate2(certDer))
                using (X509Certificate2 combined = pubCert.CopyWithPrivateKey(leafRsa))
                {
                    // In-memory PKCS#12 round-trip for Windows SChannel compatibility; leafCert.Reset() wipes key on Dispose.
                    byte[] pfx = combined.Export(X509ContentType.Pkcs12, "");
                    try
                    {
                        return new X509Certificate2(pfx, "", X509KeyStorageFlags.UserKeySet);
                    }
                    finally
                    {
                        Array.Clear(pfx, 0, pfx.Length);
                    }
                }
            }
        }

        private static byte[] BuildName(string cn, string org)
        {
            List<byte[]> rdns = new List<byte[]>();
            if (!string.IsNullOrEmpty(org))
            {
                rdns.Add(DerEncoder.Set(DerEncoder.Seq(DerEncoder.Oid("2.5.4.10"), DerEncoder.Utf8String(org))));
            }
            rdns.Add(DerEncoder.Set(DerEncoder.Seq(DerEncoder.Oid("2.5.4.3"), DerEncoder.Utf8String(cn))));
            return DerEncoder.Seq(rdns.ToArray());
        }

        private static byte[] BuildSubjectPublicKeyInfo(RSA rsa, out byte[] skiHash)
        {
            RSAParameters p = rsa.ExportParameters(false);
            byte[] rsaPubKey = DerEncoder.Seq(
                DerEncoder.IntegerUnsigned(p.Modulus),
                DerEncoder.IntegerUnsigned(p.Exponent));
            using (SHA1 sha1 = SHA1.Create())
            {
                skiHash = sha1.ComputeHash(rsaPubKey);
            }
            byte[] algId = DerEncoder.Seq(DerEncoder.Oid("1.2.840.113549.1.1.1"), DerEncoder.Null());
            return DerEncoder.Seq(algId, DerEncoder.BitString(rsaPubKey));
        }

        private static byte[] RandomSerial()
        {
            byte[] serial = new byte[16];
            Rng.GetBytes(serial);
            serial[0] = (byte)((serial[0] & 0x7F) | 0x01);
            return serial;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;

                foreach (KeyValuePair<string, X509Certificate2> kv in _leafCache)
                {
                    try { kv.Value.Reset(); kv.Value.Dispose(); } catch { }
                }
                _leafCache.Clear();

                if (_rootCert != null)
                {
                    try { _rootCert.Reset(); _rootCert.Dispose(); } catch { }
                    _rootCert = null;
                }
                if (_caKey != null)
                {
                    try { _caKey.Clear(); _caKey.Dispose(); } catch { }
                    _caKey = null;
                }
            }
        }
    }

    public sealed class ProxyDomainPolicy
    {
        private static readonly string[] BuiltInDefaultRules = new string[]
        {
            // TW (繁中服)
            "*.fate-go.com.tw",
            "fate-go.com.tw",
            // CN (簡中服)
            "*.bilibiligame.net",
            "*.biligame.net",
            "*.biligame.com",
            // JP (日服)
            "*.fate-go.jp",
            "fate-go.jp",
            // NA (美服)
            "*.fate-go.us",
            "fate-go.us",
            // KR (韓服)
            "*.fate-go.co.kr",
            "fate-go.co.kr",
            "*.netmarble.com"
        };

        private static readonly Regex ValidHostPattern = new Regex(
            @"^(\*\.)?[a-zA-Z0-9]([a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?(\.[a-zA-Z0-9]([a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?)+$",
            RegexOptions.Compiled);

        private readonly List<string> _exactHosts = new List<string>();
        private readonly List<string> _suffixes = new List<string>();

        public bool UsedExternalConfig { get; private set; }
        public int ExternalRuleCount { get; private set; }
        public int InvalidRuleCount { get; private set; }

        public static ProxyDomainPolicy Load(string externalFilePath, Action<LogLevel, string> log)
        {
            ProxyDomainPolicy policy = new ProxyDomainPolicy();
            for (int i = 0; i < BuiltInDefaultRules.Length; i++)
            {
                policy.AddValidatedRule(BuiltInDefaultRules[i]);
            }

            if (string.IsNullOrEmpty(externalFilePath) || !File.Exists(externalFilePath))
            {
                return policy;
            }

            try
            {
                string[] lines = File.ReadAllLines(externalFilePath, Encoding.UTF8);
                int added = 0;
                int invalid = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    string raw = (lines[i] ?? "").Trim();
                    if (raw.Length == 0 || raw.StartsWith("#")) continue;

                    // Reject overly broad rules like "*" or "*.com" (wildcard must have at least two labels after "*.")
                    if (IsValidRule(raw))
                    {
                        policy.AddValidatedRule(raw);
                        added++;
                    }
                    else
                    {
                        invalid++;
                        if (log != null)
                        {
                            log(LogLevel.Warn, "proxy_domains.txt 第 " + (i + 1) + " 行格式不合法已略過: " + raw);
                        }
                    }
                }

                policy.ExternalRuleCount = added;
                policy.InvalidRuleCount = invalid;
                if (added > 0)
                {
                    policy.UsedExternalConfig = true;
                    if (log != null)
                    {
                        log(LogLevel.Info, "已載入外部 proxy_domains.txt 追加 " + added + " 條合法網域規則。");
                    }
                }
                else if (invalid > 0 && log != null)
                {
                    log(LogLevel.Warn, "proxy_domains.txt 內無有效網域規則，已安全退回內建五服預設清單。");
                }
            }
            catch (Exception ex)
            {
                if (log != null)
                {
                    log(LogLevel.Warn, "讀取 proxy_domains.txt 失敗 (" + ex.Message + ")，已安全退回內建五服預設清單。");
                }
            }

            return policy;
        }

        public static bool IsValidRule(string rule)
        {
            if (string.IsNullOrEmpty(rule)) return false;
            string r = rule.Trim();
            if (r.Length > 253) return false;
            if (r == "*" || r == "*.*") return false;
            if (!ValidHostPattern.IsMatch(r)) return false;
            if (r.StartsWith("*."))
            {
                // Require at least two labels after "*.", e.g. "*.example.com" (not "*.com")
                string rest = r.Substring(2);
                if (rest.IndexOf('.') < 0) return false;
            }
            return true;
        }

        public void AddRuleForTesting(string rule)
        {
            if (IsValidRule(rule))
            {
                AddValidatedRule(rule);
            }
        }

        private void AddValidatedRule(string rule)
        {
            string r = rule.Trim().ToLowerInvariant();
            if (r.StartsWith("*."))
            {
                string suffix = r.Substring(1); // ".fate-go.com.tw"
                if (!_suffixes.Contains(suffix)) _suffixes.Add(suffix);
                string bare = r.Substring(2);
                if (!_exactHosts.Contains(bare)) _exactHosts.Add(bare);
            }
            else
            {
                if (!_exactHosts.Contains(r)) _exactHosts.Add(r);
            }
        }

        public bool ShouldDecrypt(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.Trim().ToLowerInvariant();
            for (int i = 0; i < _exactHosts.Count; i++)
            {
                if (h == _exactHosts[i]) return true;
            }
            for (int i = 0; i < _suffixes.Count; i++)
            {
                if (h.EndsWith(_suffixes[i], StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }

    public sealed class LocalMitmProxy : IDisposable
    {
        private const int MaxHeaderBytes = 65536;
        private const int MaxTopLoginCaptureBytes = 32 * 1024 * 1024; // 32 MB hard cap
        private const int StreamBufferSize = 16384;
        private const int IoTimeoutMs = 30000;

        private readonly EphemeralCaAuthority _ca;
        private readonly ProxyDomainPolicy _domainPolicy;
        private readonly Action<LogLevel, string> _log;
        private readonly Action<string, string, string> _onTopLoginCaptured;
        private readonly RemoteCertificateValidationCallback _customUpstreamValidator;
        private readonly object _stateLock = new object();
        private readonly HashSet<string> _passthroughHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<TcpClient> _activeClients = new List<TcpClient>();

        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;
        private bool _disposed;
        private int _passthroughCount;
        private int _mitmOkCount;
        private int _mitmFailCount;

        public int ListenPort { get; private set; }
        public EphemeralCaAuthority CertificateAuthority { get { return _ca; } }
        public int PassthroughConnectionCount { get { return _passthroughCount; } }
        public int MitmSuccessCount { get { return _mitmOkCount; } }
        public int MitmFailureCount { get { return _mitmFailCount; } }

        public LocalMitmProxy(
            ProxyDomainPolicy domainPolicy,
            Action<LogLevel, string> log,
            Action<string, string, string> onTopLoginCaptured,
            RemoteCertificateValidationCallback customUpstreamValidator)
        {
            _ca = new EphemeralCaAuthority();
            _domainPolicy = domainPolicy ?? ProxyDomainPolicy.Load(null, log);
            _log = log;
            _onTopLoginCaptured = onTopLoginCaptured;
            _customUpstreamValidator = customUpstreamValidator;
        }

        public void Start()
        {
            lock (_stateLock)
            {
                if (_disposed) throw new ObjectDisposedException("LocalMitmProxy");
                if (_running) return;

                // Dynamic OS-assigned loopback port (0) prevents port collisions and avoids Windows Firewall prompts
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                ListenPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _running = true;

                _acceptThread = new Thread(AcceptLoop);
                _acceptThread.IsBackground = true;
                _acceptThread.Name = "LocalMitmProxyAccept";
                _acceptThread.Start();
            }
            EmitLog(LogLevel.Info, "[Proxy] 內建輕量抓包代理已於 127.0.0.1:" + ListenPort + " 啟動（僅解密 FGO 網域，其餘純 TCP 直通）。");
        }

        public List<string> GetPassthroughHostsSnapshot()
        {
            lock (_stateLock)
            {
                List<string> list = new List<string>(_passthroughHosts);
                list.Sort(StringComparer.OrdinalIgnoreCase);
                return list;
            }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                    lock (_stateLock)
                    {
                        if (!_running)
                        {
                            try { client.Close(); } catch { }
                            return;
                        }
                        _activeClients.Add(client);
                    }
                    Thread worker = new Thread(HandleClientThread);
                    worker.IsBackground = true;
                    worker.Start(client);
                }
                catch (SocketException)
                {
                    if (!_running) return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (client != null) try { client.Close(); } catch { }
                    if (_running) EmitLog(LogLevel.Warn, "[Proxy] Accept 例外: " + ex.Message);
                }
            }
        }

        private void HandleClientThread(object obj)
        {
            TcpClient client = (TcpClient)obj;
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = IoTimeoutMs;
                client.SendTimeout = IoTimeoutMs;
                HandleClient(client);
            }
            catch { }
            finally
            {
                lock (_stateLock)
                {
                    _activeClients.Remove(client);
                }
                try { client.Close(); } catch { }
            }
        }

        private void HandleClient(TcpClient client)
        {
            NetworkStream netStream = client.GetStream();
            BufferedSocketReader reader = new BufferedSocketReader(netStream);

            byte[] headerBytes = reader.ReadHeaderBlock(MaxHeaderBytes);
            if (headerBytes == null || headerBytes.Length == 0) return;

            string headerText = Encoding.ASCII.GetString(headerBytes);
            string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return;

            string[] reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2) return;

            string method = reqParts[0].Trim().ToUpperInvariant();
            string target = reqParts[1].Trim();

            if (method == "CONNECT")
            {
                string host;
                int port;
                if (!ParseHostPort(target, 443, out host, out port))
                {
                    WriteAscii(netStream, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n");
                    return;
                }

                if (_domainPolicy.ShouldDecrypt(host))
                {
                    HandleHttpsMitm(netStream, reader, host, port);
                }
                else
                {
                    HandleTcpPassthrough(netStream, reader, host, port);
                }
            }
            else
            {
                // Health probe (e.g. GET / HTTP/1.1) or plain HTTP request
                if (target.StartsWith("/"))
                {
                    WriteAscii(netStream, "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");
                    return;
                }
                HandlePlainHttpForward(netStream, reader, headerBytes, method, target, lines);
            }
        }

        private void HandleTcpPassthrough(NetworkStream clientStream, BufferedSocketReader clientReader, string host, int port)
        {
            Interlocked.Increment(ref _passthroughCount);
            lock (_stateLock)
            {
                if (_passthroughHosts.Count < 60)
                {
                    _passthroughHosts.Add(host);
                }
            }

            using (TcpClient upstream = ConnectUpstream(host, port))
            {
                if (upstream == null)
                {
                    WriteAscii(clientStream, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                    return;
                }

                WriteAscii(clientStream, "HTTP/1.1 200 Connection Established\r\n\r\n");
                NetworkStream upStream = upstream.GetStream();

                // Flush any leftover bytes buffered after CONNECT headers
                clientReader.FlushBufferedTo(upStream);

                RelayBidirectional(clientStream, upStream);
            }
        }

        private void HandleHttpsMitm(NetworkStream clientNetStream, BufferedSocketReader preReader, string host, int port)
        {
            TcpClient upstream = null;
            SslStream upstreamSsl = null;
            SslStream clientSsl = null;

            try
            {
                upstream = ConnectUpstream(host, port);
                if (upstream == null)
                {
                    Interlocked.Increment(ref _mitmFailCount);
                    EmitLog(LogLevel.Warn, "[Proxy] 上游連線失敗: " + host + ":" + port);
                    WriteAscii(clientNetStream, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                    return;
                }

                // 1. Upstream TLS handshake FIRST (strict official server certificate validation!)
                upstreamSsl = _customUpstreamValidator != null
                    ? new SslStream(upstream.GetStream(), false, _customUpstreamValidator)
                    : new SslStream(upstream.GetStream(), false);
                upstreamSsl.ReadTimeout = IoTimeoutMs;
                upstreamSsl.WriteTimeout = IoTimeoutMs;

                SslProtocols upstreamProtocols = SslProtocols.Tls12;
                try
                {
                    // Allow TLS 1.3 (0x3000) alongside TLS 1.2 if supported by OS/runtime, fallback to Tls12
                    upstreamSsl.AuthenticateAsClient(host, null, SslProtocols.Tls12 | (SslProtocols)0x3000, false);
                }
                catch (ArgumentException)
                {
                    upstreamSsl.AuthenticateAsClient(host, null, upstreamProtocols, false);
                }
                catch (NotSupportedException)
                {
                    upstreamSsl.AuthenticateAsClient(host, null, upstreamProtocols, false);
                }

                // 2. Acknowledge CONNECT tunnel to Android client
                WriteAscii(clientNetStream, "HTTP/1.1 200 Connection Established\r\n\r\n");

                // 3. Downstream TLS handshake with Android client using cached ephemeral leaf cert
                X509Certificate2 leafCert = _ca.GetOrCreateLeafCert(host);
                Stream clientRawStream = preReader.HasBufferedData
                    ? (Stream)new PrefixedStream(preReader.DrainBuffer(), clientNetStream)
                    : (Stream)clientNetStream;
                clientSsl = new SslStream(clientRawStream, false);
                clientSsl.ReadTimeout = IoTimeoutMs;
                clientSsl.WriteTimeout = IoTimeoutMs;
                clientSsl.AuthenticateAsServer(leafCert, false, SslProtocols.Tls12, false);

                Interlocked.Increment(ref _mitmOkCount);
                EmitLog(LogLevel.Info, "[Proxy] CONNECT " + host + ":" + port + " -> TLS 握手成功 (" + clientSsl.SslProtocol + ")");

                // 4. Full HTTP/1.1 Keep-Alive streaming & topLogin side-channel capture loop
                RelayHttp11Loop(clientSsl, upstreamSsl, host);
            }
            catch (Exception ex)
            {
                if (!_running) return;
                Interlocked.Increment(ref _mitmFailCount);
                string msg = ex.InnerException != null ? (ex.Message + " (" + ex.InnerException.Message + ")") : ex.Message;
                EmitLog(LogLevel.Warn, "[Proxy] MITM 連線異常 (" + host + ":" + port + "): " + msg);
            }
            finally
            {
                if (clientSsl != null) try { clientSsl.Dispose(); } catch { }
                if (upstreamSsl != null) try { upstreamSsl.Dispose(); } catch { }
                if (upstream != null) try { upstream.Close(); } catch { }
            }
        }

        private void HandlePlainHttpForward(
            NetworkStream clientStream,
            BufferedSocketReader clientReader,
            byte[] firstHeaderBytes,
            string method,
            string fullUrl,
            string[] lines)
        {
            Uri uri;
            if (!Uri.TryCreate(fullUrl, UriKind.Absolute, out uri))
            {
                WriteAscii(clientStream, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n");
                return;
            }
            string host = uri.Host;
            int port = uri.Port > 0 ? uri.Port : 80;

            using (TcpClient upstream = ConnectUpstream(host, port))
            {
                if (upstream == null)
                {
                    WriteAscii(clientStream, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n");
                    return;
                }
                NetworkStream upStream = upstream.GetStream();
                // Rewrite absolute-form request-target to origin-form
                string pathAndQuery = uri.PathAndQuery;
                string[] parts = lines[0].Split(' ');
                string httpVer = parts.Length >= 3 ? parts[2] : "HTTP/1.1";
                StringBuilder sb = new StringBuilder();
                sb.Append(method).Append(' ').Append(pathAndQuery).Append(' ').Append(httpVer).Append("\r\n");
                for (int i = 1; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase)) continue;
                    sb.Append(lines[i]).Append("\r\n");
                }
                byte[] rewritten = Encoding.ASCII.GetBytes(sb.ToString());
                upStream.Write(rewritten, 0, rewritten.Length);
                clientReader.FlushBufferedTo(upStream);
                RelayBidirectional(clientStream, upStream);
            }
        }

        private void RelayHttp11Loop(Stream clientStream, Stream upstreamStream, string host)
        {
            BufferedSocketReader cliReader = new BufferedSocketReader(clientStream);
            BufferedSocketReader upReader = new BufferedSocketReader(upstreamStream);

            int handledRequests = 0;
            while (_running)
            {
                // --- 1. Read HTTP request headers from client ---
                byte[] reqHeaderBytes;
                try
                {
                    reqHeaderBytes = cliReader.ReadHeaderBlock(MaxHeaderBytes);
                }
                catch (IOException)
                {
                    // Normal idle Keep-Alive timeout or peer close between requests
                    if (handledRequests > 0 || !_running) break;
                    throw;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                if (reqHeaderBytes == null || reqHeaderBytes.Length == 0) break;
                handledRequests++;

                HttpMessageMeta reqMeta = ParseHeaders(reqHeaderBytes, true);
                if (reqMeta == null) break;

                // Forward request headers immediately to upstream
                upstreamStream.Write(reqHeaderBytes, 0, reqHeaderBytes.Length);

                // Stream request body while sniffing up to 8 KB to detect key=toplogin
                MemoryStream reqSniff = new MemoryStream(4096);
                bool reqBodyOk = ForwardBody(cliReader, upstreamStream, reqMeta, reqSniff, 8192);
                upstreamStream.Flush();
                if (!reqBodyOk) break;

                string sniffText = Encoding.UTF8.GetString(reqSniff.ToArray());
                bool isTopLoginReq =
                    (reqMeta.Target != null && reqMeta.Target.IndexOf("toplogin", StringComparison.OrdinalIgnoreCase) >= 0) ||
                    sniffText.IndexOf("key=toplogin", StringComparison.OrdinalIgnoreCase) >= 0;

                // --- 2. Read HTTP response headers from upstream (skip 1xx interim responses) ---
                byte[] respHeaderBytes = null;
                HttpMessageMeta respMeta = null;
                while (_running)
                {
                    respHeaderBytes = upReader.ReadHeaderBlock(MaxHeaderBytes);
                    if (respHeaderBytes == null || respHeaderBytes.Length == 0) return;

                    respMeta = ParseHeaders(respHeaderBytes, false);
                    if (respMeta == null) return;

                    // Forward response headers immediately to client
                    clientStream.Write(respHeaderBytes, 0, respHeaderBytes.Length);

                    if (respMeta.StatusCode >= 100 && respMeta.StatusCode < 200 && respMeta.StatusCode != 101)
                    {
                        clientStream.Flush();
                        continue;
                    }
                    break;
                }

                // --- 3. Stream response body to client; side-channel capture ONLY when isTopLoginReq ---
                bool noResponseBody =
                    reqMeta.Method == "HEAD" ||
                    respMeta.StatusCode == 204 ||
                    respMeta.StatusCode == 304 ||
                    (respMeta.StatusCode >= 100 && respMeta.StatusCode < 200);

                MemoryStream captureBuf = (isTopLoginReq && !noResponseBody) ? new MemoryStream() : null;
                bool captureAbortedByCap = false;
                bool respOk = true;

                if (!noResponseBody)
                {
                    respOk = ForwardBodyWithCapFlag(upReader, clientStream, respMeta, captureBuf, MaxTopLoginCaptureBytes, out captureAbortedByCap);
                }
                clientStream.Flush();

                if (isTopLoginReq)
                {
                    if (captureAbortedByCap)
                    {
                        EmitLog(LogLevel.Warn, "[Proxy] topLogin 旁路緩存超過 32 MB 上限，已安全放棄緩存僅持續轉發。");
                    }
                    else if (captureBuf != null && captureBuf.Length > 100)
                    {
                        TryProcessCapturedResponse(host, respMeta, captureBuf.ToArray());
                    }
                    else
                    {
                        EmitLog(LogLevel.Info, "[Proxy] 收到 toplogin 請求 (" + host + ")，HTTP " + respMeta.StatusCode + "，回應大小 " + (captureBuf != null ? captureBuf.Length : 0) + " bytes。");
                    }
                }

                if (!respOk || reqMeta.ConnectionClose || respMeta.ConnectionClose || respMeta.ReadUntilEof)
                {
                    break;
                }
            }
        }

        private void TryProcessCapturedResponse(string host, HttpMessageMeta respMeta, byte[] bodyBytes)
        {
            try
            {
                byte[] payload = bodyBytes;
                string ce = respMeta.ContentEncoding ?? "";
                if (ce.IndexOf("gzip", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    payload = DecompressGzip(bodyBytes);
                }
                else if (ce.IndexOf("deflate", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    payload = DecompressDeflate(bodyBytes);
                }

                string rawText;
                string decodedJson;
                if (ExporterEngine.TryExtractAndDecodeTopLoginBytes(payload, out rawText, out decodedJson))
                {
                    EmitLog(LogLevel.Success, string.Format("[Proxy] 擷取到 FGO topLogin ({0} | HTTP {1} | {2:N0} bytes) -> 解碼成功！", host, respMeta.StatusCode, payload.Length));
                    Action<string, string, string> cb = _onTopLoginCaptured;
                    if (cb != null)
                    {
                        cb(rawText, decodedJson, "LocalMitmProxy:" + host);
                    }
                }
                else
                {
                    EmitLog(LogLevel.Info, string.Format("[Proxy] 檢視 toplogin 回應 ({0} | HTTP {1} | {2:N0} bytes)，非完整登入資料（可能為維護或重導回應）。", host, respMeta.StatusCode, payload.Length));
                }
            }
            catch (Exception ex)
            {
                EmitLog(LogLevel.Warn, "[Proxy] 解析 topLogin 回應失敗: " + ex.Message);
            }
        }

        private static byte[] DecompressGzip(byte[] data)
        {
            using (MemoryStream ms = new MemoryStream(data))
            using (GZipStream gz = new GZipStream(ms, CompressionMode.Decompress))
            using (MemoryStream outMs = new MemoryStream())
            {
                gz.CopyTo(outMs);
                return outMs.ToArray();
            }
        }

        private static byte[] DecompressDeflate(byte[] data)
        {
            // Handle optional 2-byte zlib header (0x78) if present
            int offset = (data.Length >= 2 && data[0] == 0x78) ? 2 : 0;
            using (MemoryStream ms = new MemoryStream(data, offset, data.Length - offset))
            using (DeflateStream ds = new DeflateStream(ms, CompressionMode.Decompress))
            using (MemoryStream outMs = new MemoryStream())
            {
                ds.CopyTo(outMs);
                return outMs.ToArray();
            }
        }

        private static bool ForwardBody(BufferedSocketReader src, Stream dst, HttpMessageMeta meta, MemoryStream tee, int teeMaxBytes)
        {
            bool capHit;
            return ForwardBodyWithCapFlag(src, dst, meta, tee, teeMaxBytes, out capHit);
        }

        private static bool ForwardBodyWithCapFlag(
            BufferedSocketReader src,
            Stream dst,
            HttpMessageMeta meta,
            MemoryStream tee,
            int teeMaxBytes,
            out bool capExceeded)
        {
            capExceeded = false;
            bool teeActive = (tee != null);

            if (meta.IsChunked)
            {
                byte[] buf = new byte[StreamBufferSize];
                while (true)
                {
                    string sizeLine = src.ReadLineAscii(4096);
                    if (sizeLine == null) return false;

                    WriteAscii(dst, sizeLine + "\r\n");

                    string hexPart = sizeLine;
                    int semi = hexPart.IndexOf(';');
                    if (semi >= 0) hexPart = hexPart.Substring(0, semi);
                    hexPart = hexPart.Trim();

                    long chunkSize;
                    if (!long.TryParse(hexPart, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out chunkSize) || chunkSize < 0)
                    {
                        return false;
                    }

                    if (chunkSize == 0)
                    {
                        // Forward optional trailers until empty line
                        while (true)
                        {
                            string trailer = src.ReadLineAscii(8192);
                            if (trailer == null) return false;
                            WriteAscii(dst, trailer + "\r\n");
                            if (trailer.Length == 0) break;
                        }
                        return true;
                    }

                    long remaining = chunkSize;
                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(buf.Length, remaining);
                        int n = src.Read(buf, 0, toRead);
                        if (n <= 0) return false;
                        dst.Write(buf, 0, n);
                        if (teeActive)
                        {
                            if (tee.Length + n <= teeMaxBytes)
                            {
                                tee.Write(buf, 0, n);
                            }
                            else
                            {
                                teeActive = false;
                                capExceeded = true;
                                tee.SetLength(0);
                            }
                        }
                        remaining -= n;
                    }

                    // Consume and forward trailing CRLF of chunk
                    string crlf = src.ReadLineAscii(16);
                    if (crlf == null) return false;
                    WriteAscii(dst, crlf + "\r\n");
                }
            }

            if (meta.HasContentLength)
            {
                long remaining = meta.ContentLength;
                byte[] buf = new byte[StreamBufferSize];
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(buf.Length, remaining);
                    int n = src.Read(buf, 0, toRead);
                    if (n <= 0) return false;
                    dst.Write(buf, 0, n);
                    if (teeActive)
                    {
                        if (tee.Length + n <= teeMaxBytes)
                        {
                            tee.Write(buf, 0, n);
                        }
                        else
                        {
                            teeActive = false;
                            capExceeded = true;
                            tee.SetLength(0);
                        }
                    }
                    remaining -= n;
                }
                return true;
            }

            if (meta.ReadUntilEof)
            {
                byte[] buf = new byte[StreamBufferSize];
                while (true)
                {
                    int n = src.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    dst.Write(buf, 0, n);
                    if (teeActive)
                    {
                        if (tee.Length + n <= teeMaxBytes)
                        {
                            tee.Write(buf, 0, n);
                        }
                        else
                        {
                            teeActive = false;
                            capExceeded = true;
                            tee.SetLength(0);
                        }
                    }
                }
                return true;
            }

            // No body (e.g. GET request without Content-Length or Transfer-Encoding)
            return true;
        }

        private static HttpMessageMeta ParseHeaders(byte[] headerBytes, bool isRequest)
        {
            string text = Encoding.ASCII.GetString(headerBytes);
            string[] lines = text.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0 || string.IsNullOrEmpty(lines[0])) return null;

            HttpMessageMeta meta = new HttpMessageMeta();
            string[] first = lines[0].Split(' ');
            if (isRequest)
            {
                if (first.Length < 2) return null;
                meta.Method = first[0].Trim().ToUpperInvariant();
                meta.Target = first[1].Trim();
                meta.HttpVersion = first.Length >= 3 ? first[2].Trim() : "HTTP/1.1";
            }
            else
            {
                if (first.Length < 2) return null;
                meta.HttpVersion = first[0].Trim();
                int code;
                if (!int.TryParse(first[1].Trim(), out code)) return null;
                meta.StatusCode = code;
            }

            bool sawConnectionClose = false;
            bool sawKeepAlive = false;
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) break;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim();
                string val = line.Substring(colon + 1).Trim();

                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    long cl;
                    if (long.TryParse(val, out cl) && cl >= 0)
                    {
                        meta.HasContentLength = true;
                        meta.ContentLength = cl;
                    }
                }
                else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                {
                    if (val.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        meta.IsChunked = true;
                    }
                }
                else if (name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase))
                {
                    meta.ContentEncoding = val;
                }
                else if (name.Equals("Connection", StringComparison.OrdinalIgnoreCase))
                {
                    if (val.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0) sawConnectionClose = true;
                    if (val.IndexOf("keep-alive", StringComparison.OrdinalIgnoreCase) >= 0) sawKeepAlive = true;
                }
            }

            if (meta.IsChunked)
            {
                // RFC 7230: Transfer-Encoding overrides Content-Length
                meta.HasContentLength = false;
                meta.ContentLength = 0;
            }

            if (meta.HttpVersion.Equals("HTTP/1.0", StringComparison.OrdinalIgnoreCase))
            {
                meta.ConnectionClose = !sawKeepAlive;
            }
            else
            {
                meta.ConnectionClose = sawConnectionClose;
            }

            if (!isRequest && !meta.IsChunked && !meta.HasContentLength)
            {
                meta.ReadUntilEof = true;
            }

            return meta;
        }

        private static TcpClient ConnectUpstream(string host, int port)
        {
            TcpClient tcp = new TcpClient();
            try
            {
                tcp.NoDelay = true;
                tcp.ReceiveTimeout = IoTimeoutMs;
                tcp.SendTimeout = IoTimeoutMs;
                IAsyncResult ar = tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(15000, false))
                {
                    try { tcp.Close(); } catch { }
                    return null;
                }
                tcp.EndConnect(ar);
                return tcp;
            }
            catch
            {
                try { tcp.Close(); } catch { }
                return null;
            }
        }

        private static void RelayBidirectional(Stream a, Stream b)
        {
            ManualResetEvent done = new ManualResetEvent(false);
            Thread t = new Thread(delegate()
            {
                try { CopyStream(b, a); } catch { }
                finally { try { done.Set(); } catch { } }
            });
            t.IsBackground = true;
            t.Start();

            try { CopyStream(a, b); } catch { }
            try { done.WaitOne(1500); } catch { }
            try { done.Close(); } catch { }
        }

        private static void CopyStream(Stream src, Stream dst)
        {
            byte[] buf = new byte[StreamBufferSize];
            while (true)
            {
                int n = src.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                dst.Write(buf, 0, n);
                dst.Flush();
            }
        }

        private static bool ParseHostPort(string target, int defaultPort, out string host, out int port)
        {
            host = null;
            port = defaultPort;
            if (string.IsNullOrEmpty(target)) return false;

            int colon = target.LastIndexOf(':');
            if (colon > 0 && colon < target.Length - 1 && !target.EndsWith("]"))
            {
                host = target.Substring(0, colon).Trim('[', ']');
                int parsed;
                if (!int.TryParse(target.Substring(colon + 1), out parsed) || parsed <= 0 || parsed > 65535)
                {
                    return false;
                }
                port = parsed;
            }
            else
            {
                host = target.Trim('[', ']');
            }
            return !string.IsNullOrEmpty(host);
        }

        private static void WriteAscii(Stream s, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            s.Write(bytes, 0, bytes.Length);
        }

        private void EmitLog(LogLevel level, string msg)
        {
            Action<LogLevel, string> cb = _log;
            if (cb != null)
            {
                try { cb(level, msg); } catch { }
            }
        }

        public void Dispose()
        {
            lock (_stateLock)
            {
                if (_disposed) return;
                _disposed = true;
                _running = false;

                if (_listener != null)
                {
                    try { _listener.Stop(); } catch { }
                    _listener = null;
                }
                for (int i = 0; i < _activeClients.Count; i++)
                {
                    try { _activeClients[i].Close(); } catch { }
                }
                _activeClients.Clear();
            }

            if (_ca != null)
            {
                try { _ca.Dispose(); } catch { }
            }
        }

        private sealed class HttpMessageMeta
        {
            public string Method;
            public string Target;
            public string HttpVersion;
            public int StatusCode;
            public bool HasContentLength;
            public long ContentLength;
            public bool IsChunked;
            public string ContentEncoding;
            public bool ConnectionClose;
            public bool ReadUntilEof;
        }

        private sealed class BufferedSocketReader
        {
            private readonly Stream _stream;
            private readonly byte[] _buf = new byte[16384];
            private int _pos;
            private int _len;

            public BufferedSocketReader(Stream stream) { _stream = stream; }
            public bool HasBufferedData { get { return _pos < _len; } }

            public byte[] DrainBuffer()
            {
                if (_pos >= _len) return new byte[0];
                int rem = _len - _pos;
                byte[] res = new byte[rem];
                Buffer.BlockCopy(_buf, _pos, res, 0, rem);
                _pos = 0;
                _len = 0;
                return res;
            }

            public void FlushBufferedTo(Stream dst)
            {
                if (_pos < _len)
                {
                    dst.Write(_buf, _pos, _len - _pos);
                    _pos = 0;
                    _len = 0;
                }
            }

            private bool Fill()
            {
                _pos = 0;
                _len = _stream.Read(_buf, 0, _buf.Length);
                return _len > 0;
            }

            public int Read(byte[] dest, int offset, int count)
            {
                if (_pos < _len)
                {
                    int avail = Math.Min(count, _len - _pos);
                    Buffer.BlockCopy(_buf, _pos, dest, offset, avail);
                    _pos += avail;
                    return avail;
                }
                return _stream.Read(dest, offset, count);
            }

            public byte[] ReadHeaderBlock(int maxBytes)
            {
                using (MemoryStream ms = new MemoryStream(1024))
                {
                    int matchState = 0; // looking for \r\n\r\n
                    while (ms.Length < maxBytes)
                    {
                        if (_pos >= _len)
                        {
                            if (!Fill()) return ms.Length > 0 ? null : new byte[0];
                        }
                        byte b = _buf[_pos++];
                        ms.WriteByte(b);
                        if (matchState == 0 && b == '\r') matchState = 1;
                        else if (matchState == 1 && b == '\n') matchState = 2;
                        else if (matchState == 2 && b == '\r') matchState = 3;
                        else if (matchState == 3 && b == '\n') return ms.ToArray();
                        else matchState = (b == '\r') ? 1 : 0;
                    }
                    return null;
                }
            }

            public string ReadLineAscii(int maxBytes)
            {
                using (MemoryStream ms = new MemoryStream(64))
                {
                    while (ms.Length < maxBytes)
                    {
                        if (_pos >= _len)
                        {
                            if (!Fill()) return null;
                        }
                        byte b = _buf[_pos++];
                        if (b == '\n')
                        {
                            byte[] raw = ms.ToArray();
                            int len = raw.Length;
                            if (len > 0 && raw[len - 1] == '\r') len--;
                            return Encoding.ASCII.GetString(raw, 0, len);
                        }
                        ms.WriteByte(b);
                    }
                    return null;
                }
            }
        }

        private sealed class PrefixedStream : Stream
        {
            private readonly byte[] _prefix;
            private int _prefixPos;
            private readonly Stream _inner;

            public PrefixedStream(byte[] prefix, Stream inner)
            {
                _prefix = prefix ?? new byte[0];
                _inner = inner;
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return _inner.CanWrite; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { _inner.Flush(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { _inner.Write(buffer, offset, count); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_prefixPos < _prefix.Length)
                {
                    int n = Math.Min(count, _prefix.Length - _prefixPos);
                    Buffer.BlockCopy(_prefix, _prefixPos, buffer, offset, n);
                    _prefixPos += n;
                    return n;
                }
                return _inner.Read(buffer, offset, count);
            }
        }
    }
}
