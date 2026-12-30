using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FieldCommissioningLog.Helpers;

namespace FieldCommissioningLog.Services
{
    public sealed class ArchiveVerifyResult
    {
        public string ArchivePath { get; set; }
        public long ArchiveSize { get; set; }
        public string ArchiveSha256 { get; set; }
        /// <summary>内容完整性（哈希/清单）是否通过。</summary>
        public bool IntegrityOk { get; set; }
        public List<string> Problems { get; } = new List<string>();
        public string IntegrityText { get; set; }
        /// <summary>ArchiveSignatureStatus 常量。</summary>
        public string SignatureStatus { get; set; }
        public string SignatureText { get; set; }
        public string SignatureDetail { get; set; }
        public string SignerSubject { get; set; }
        public string SignerThumbprint { get; set; }
        public string CertNotBefore { get; set; }
        public string CertNotAfter { get; set; }
        public bool RevocationChecked { get; set; }
        public string ArchiveId { get; set; }
        public string FormatVersion { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public string ExportTimeText { get; set; }
        public string ExportedByText { get; set; }
        public string ManifestDigest { get; set; }
        public ArchiveManifest Manifest { get; set; }
        public ArchiveIntegrity Integrity { get; set; }
        public ArchiveSignatureFile SignatureFile { get; set; }
        public ArchiveHandSignatureMeta HandSignatureMeta { get; set; }
        public Dictionary<string, byte[]> Files { get; set; }
        public string TaskJson { get; set; }
        public string ChecklistJson { get; set; }
        public string HistoryJson { get; set; }
        public string MembersJson { get; set; }
        public string UpdatesJson { get; set; }
        public string IssuesJson { get; set; }
        public byte[] ReportPdf { get; set; }
    }

    /// <summary>
    /// .fclogx 打开时验证：拒绝绝对路径、目录穿越、重复路径与 ZIP 解压炸弹；
    /// 分别给出“内容完整性（哈希/清单）”与“可信来源签名（证书）”两层结论，互不替代；离线不检查吊销状态。
    /// </summary>
    public sealed class ArchiveVerifier
    {
        private readonly AppPaths _paths;
        private readonly TimeService _time;
        private readonly ArchiveVerifyOptions _options;

        public ArchiveVerifier(AppPaths paths, TimeService time, ArchiveVerifyOptions options = null)
        {
            _paths = paths;
            _time = time;
            _options = options ?? new ArchiveVerifyOptions();
        }

        /// <summary>规范化并校验 ZIP 条目路径；返回 null 表示拒绝（reason 说明原因）。</summary>
        public static string NormalizeEntryPath(string raw, out string reason)
        {
            reason = null;
            if (string.IsNullOrEmpty(raw)) { reason = "空路径"; return null; }
            if (raw.IndexOf('\0') >= 0) { reason = "含空字符"; return null; }
            string p = raw.Replace('\\', '/');
            if (p.StartsWith("/")) { reason = "绝对路径"; return null; }
            if (p.Length >= 2 && p[1] == ':') { reason = "包含盘符"; return null; }
            string[] parts = p.Split('/');
            foreach (var seg in parts)
            {
                if (seg.Length == 0) { reason = "包含空路径段"; return null; }
                if (seg == "." || seg == "..") { reason = "目录穿越"; return null; }
                if (seg.IndexOf(':') >= 0) { reason = "包含冒号（盘符/数据流）"; return null; }
                if (seg.Trim().Length == 0) { reason = "空白路径段"; return null; }
                if (seg.EndsWith(".") || seg.EndsWith(" ")) { reason = "路径段以点或空格结尾"; return null; }
            }
            return p;
        }

        public ArchiveVerifyResult Verify(string archivePath)
        {
            var r = new ArchiveVerifyResult
            {
                ArchivePath = archivePath,
                SignatureStatus = ArchiveSignatureStatus.NotProvided,
                IntegrityOk = false,
                Files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            };
            if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            {
                r.Problems.Add("归档文件不存在");
                Finish(r);
                return r;
            }
            r.ArchiveSize = new FileInfo(archivePath).Length;
            try
            {
                r.ArchiveSha256 = Sha256Helper.ComputeFile(archivePath);
            }
            catch (Exception ex)
            {
                r.Problems.Add("无法读取归档文件：" + ex.Message);
                Finish(r);
                return r;
            }

            try
            {
                using (var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    if (zip.Entries.Count > _options.MaxEntries)
                    {
                        r.Problems.Add("归档条目数量超过上限（ZIP 解压炸弹防护）：" + zip.Entries.Count);
                        Finish(r);
                        return r;
                    }
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    long total = 0;
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        string raw = entry.FullName;
                        if (raw.EndsWith("/") || raw.EndsWith("\\")) continue; // 目录条目
                        string reason;
                        string norm = NormalizeEntryPath(raw, out reason);
                        if (norm == null)
                        {
                            r.Problems.Add("路径异常：拒绝条目 " + raw + "（" + reason + "）");
                            continue;
                        }
                        if (!seen.Add(norm))
                        {
                            r.Problems.Add("重复路径：" + norm);
                            continue;
                        }
                        if (entry.Length > _options.MaxSingleEntryBytes)
                        {
                            r.Problems.Add("条目过大（ZIP 解压炸弹防护）：" + norm);
                            continue;
                        }
                        total += entry.Length;
                        if (total > _options.MaxTotalUncompressedBytes)
                        {
                            r.Problems.Add("解压总大小超过上限（ZIP 解压炸弹防护）");
                            break;
                        }
                        using (var s = entry.Open())
                        using (var ms = new MemoryStream())
                        {
                            var buf = new byte[81920];
                            int n;
                            long copied = 0;
                            while ((n = s.Read(buf, 0, buf.Length)) > 0)
                            {
                                copied += n;
                                if (copied > _options.MaxSingleEntryBytes)
                                {
                                    r.Problems.Add("条目解压后超过上限（ZIP 解压炸弹防护）：" + norm);
                                    ms.SetLength(0);
                                    break;
                                }
                                ms.Write(buf, 0, n);
                            }
                            if (ms.Length == copied && copied <= _options.MaxSingleEntryBytes) r.Files[norm] = ms.ToArray();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                r.Problems.Add("归档不是有效的 ZIP 容器或已损坏：" + ex.Message);
                Finish(r);
                return r;
            }

            ParseManifestAndIntegrity(r);
            CheckFilesAgainstLists(r);
            ParsePayloads(r);
            VerifySignature(r);
            Finish(r);
            return r;
        }

        private static string Utf8(byte[] bytes)
        {
            return Encoding.UTF8.GetString(bytes ?? new byte[0]);
        }

        private void ParseManifestAndIntegrity(ArchiveVerifyResult r)
        {
            byte[] mb, ib;
            if (r.Files.TryGetValue(ArchiveFormat.ManifestPath, out mb))
            {
                try { r.Manifest = JsonHelper.Deserialize<ArchiveManifest>(Utf8(mb)); }
                catch (Exception ex) { r.Problems.Add("manifest.json 无法解析：" + ex.Message); }
            }
            else
            {
                r.Problems.Add("缺少 manifest.json");
            }
            if (r.Files.TryGetValue(ArchiveFormat.IntegrityPath, out ib))
            {
                try { r.Integrity = JsonHelper.Deserialize<ArchiveIntegrity>(Utf8(ib)); }
                catch (Exception ex) { r.Problems.Add("integrity.json 无法解析：" + ex.Message); }
            }
            else
            {
                r.Problems.Add("缺少 integrity.json");
            }

            if (r.Manifest != null)
            {
                var m = r.Manifest;
                r.ArchiveId = m.ArchiveId;
                r.FormatVersion = m.FormatVersion;
                r.TaskNo = m.TaskNo;
                r.TaskName = m.TaskName;
                r.ExportTimeText = m.ExportTimeText;
                r.ExportedByText = m.ExportedBy != null ? m.ExportedBy.Name + "（" + m.ExportedBy.EmployeeNo + "）" : string.Empty;
                if (!string.Equals(m.FormatVersion, ArchiveFormat.FormatVersion, StringComparison.Ordinal))
                {
                    r.Problems.Add("归档格式版本不受支持：" + (m.FormatVersion ?? "(空)") + "（本程序支持 " + ArchiveFormat.FormatVersion + "）");
                }
                if (string.IsNullOrEmpty(m.ArchiveId)) r.Problems.Add("manifest.json 缺少归档 ID");
            }
        }

        private void CheckFilesAgainstLists(ArchiveVerifyResult r)
        {
            if (r.Manifest != null && r.Manifest.Files != null)
            {
                var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var fe in r.Manifest.Files)
                {
                    if (fe == null || string.IsNullOrEmpty(fe.Path)) continue;
                    string reason;
                    string norm = NormalizeEntryPath(fe.Path, out reason);
                    if (norm == null) { r.Problems.Add("清单路径异常：" + fe.Path + "（" + reason + "）"); continue; }
                    listed.Add(norm);
                    byte[] data;
                    if (!r.Files.TryGetValue(norm, out data)) { r.Problems.Add("文件缺失（manifest 清单）：" + norm); continue; }
                    if (data.LongLength != fe.Length) r.Problems.Add("大小不符（manifest 清单）：" + norm);
                    else if (!string.Equals(Sha256Helper.ComputeBytes(data), fe.Sha256, StringComparison.OrdinalIgnoreCase)) r.Problems.Add("哈希不符（manifest 清单）：" + norm);
                }
                foreach (var kv in r.Files)
                {
                    if (kv.Key == ArchiveFormat.ManifestPath || kv.Key == ArchiveFormat.IntegrityPath || kv.Key == ArchiveFormat.SigningPath) continue;
                    if (!listed.Contains(kv.Key)) r.Problems.Add("文件未在 manifest 清单中登记（额外文件）：" + kv.Key);
                }
            }

            if (r.Integrity != null)
            {
                var integ = r.Integrity;
                if (!string.Equals(integ.Algorithm, "SHA-256", StringComparison.OrdinalIgnoreCase))
                {
                    r.Problems.Add("integrity.json 哈希算法不受支持：" + integ.Algorithm);
                }
                var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (integ.Files != null)
                {
                    foreach (var fe in integ.Files)
                    {
                        if (fe == null || string.IsNullOrEmpty(fe.Path)) continue;
                        string reason;
                        string norm = NormalizeEntryPath(fe.Path, out reason);
                        if (norm == null) { r.Problems.Add("完整性清单路径异常：" + fe.Path + "（" + reason + "）"); continue; }
                        listed.Add(norm);
                        byte[] data;
                        if (!r.Files.TryGetValue(norm, out data)) { r.Problems.Add("文件缺失：" + norm); continue; }
                        if (data.LongLength != fe.Length) r.Problems.Add("大小不符：" + norm);
                        else if (!string.Equals(Sha256Helper.ComputeBytes(data), fe.Sha256, StringComparison.OrdinalIgnoreCase)) r.Problems.Add("哈希不符（内容被替换/修改）：" + norm);
                    }
                }
                foreach (var kv in r.Files)
                {
                    if (kv.Key == ArchiveFormat.IntegrityPath || kv.Key == ArchiveFormat.SigningPath) continue;
                    if (!listed.Contains(kv.Key)) r.Problems.Add("额外文件（不在完整性清单中）：" + kv.Key);
                }
            }
        }

        private static T ParseJson<T>(ArchiveVerifyResult r, Dictionary<string, byte[]> files, string path) where T : class
        {
            byte[] b;
            if (!files.TryGetValue(path, out b)) return null;
            try { return JsonHelper.Deserialize<T>(Utf8(b)); }
            catch { return null; }
        }

        private void ParsePayloads(ArchiveVerifyResult r)
        {
            byte[] b;
            if (r.Files.TryGetValue("task.json", out b)) r.TaskJson = Utf8(b);
            if (r.Files.TryGetValue("checklist.json", out b)) r.ChecklistJson = Utf8(b);
            if (r.Files.TryGetValue("history.json", out b)) r.HistoryJson = Utf8(b);
            if (r.Files.TryGetValue("members.json", out b)) r.MembersJson = Utf8(b);
            if (r.Files.TryGetValue("updates.json", out b)) r.UpdatesJson = Utf8(b);
            if (r.Files.TryGetValue("issues.json", out b)) r.IssuesJson = Utf8(b);
            if (r.Files.TryGetValue(ArchiveFormat.ReportPath, out b)) r.ReportPdf = b;
            r.HandSignatureMeta = ParseJson<ArchiveHandSignatureMeta>(r, r.Files, ArchiveFormat.SignatureMetaPath);
        }

        private void VerifySignature(ArchiveVerifyResult r)
        {
            r.RevocationChecked = false;
            byte[] sb;
            if (!r.Files.TryGetValue(ArchiveFormat.SigningPath, out sb))
            {
                r.SignatureStatus = ArchiveSignatureStatus.NotProvided;
                r.SignatureText = "可信来源签名：未提供";
                r.SignatureDetail = "归档未包含数字签名，仅提供哈希完整性校验；哈希只能证明内容与清单一致，不证明来源身份。";
                return;
            }
            ArchiveSignatureFile sf;
            try
            {
                sf = JsonHelper.Deserialize<ArchiveSignatureFile>(Utf8(sb));
            }
            catch (Exception ex)
            {
                r.SignatureStatus = ArchiveSignatureStatus.Error;
                r.SignatureText = ArchiveSignatureStatus.Display(r.SignatureStatus);
                r.SignatureDetail = "签名文件无法解析：" + ex.Message;
                return;
            }
            r.SignatureFile = sf;
            if (sf == null)
            {
                r.SignatureStatus = ArchiveSignatureStatus.Error;
                r.SignatureText = ArchiveSignatureStatus.Display(r.SignatureStatus);
                r.SignatureDetail = "签名文件为空。";
                return;
            }
            r.SignerSubject = sf.SignerSubject;
            r.SignerThumbprint = sf.SignerThumbprint;
            r.CertNotBefore = sf.NotBeforeUtc;
            r.CertNotAfter = sf.NotAfterUtc;

            if (!string.Equals(sf.Type, "FclogxSignatureV1", StringComparison.Ordinal))
            {
                SetInvalid(r, "签名类型不受支持：" + sf.Type);
                return;
            }
            if (!string.Equals(sf.DigestAlgorithm, "SHA-256", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(sf.SignatureAlgorithm, "RSA-PKCS1-SHA256", StringComparison.OrdinalIgnoreCase))
            {
                SetInvalid(r, "签名算法不受支持：" + sf.DigestAlgorithm + " / " + sf.SignatureAlgorithm);
                return;
            }
            byte[] mb;
            if (!r.Files.TryGetValue(ArchiveFormat.ManifestPath, out mb))
            {
                SetInvalid(r, "缺少 manifest.json，无法验证签名覆盖的清单摘要。");
                return;
            }
            string manifestDigest = Sha256Helper.ComputeBytes(mb);
            r.ManifestDigest = manifestDigest;
            if (!string.Equals(manifestDigest, sf.ManifestDigest, StringComparison.OrdinalIgnoreCase))
            {
                SetInvalid(r, "签名覆盖的清单摘要与当前 manifest.json 不一致（清单被修改或签名被替换）。");
                return;
            }

            X509Certificate2 cert = null;
            try
            {
                cert = new X509Certificate2(Convert.FromBase64String(sf.CertificateBase64 ?? string.Empty));
                r.SignerSubject = cert.Subject;
                r.SignerThumbprint = cert.Thumbprint;
                r.CertNotBefore = cert.NotBefore.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss");
                r.CertNotAfter = cert.NotAfter.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss");
                r.SignatureDetail = "签名证书：" + cert.Subject + "（指纹 " + cert.Thumbprint + "）；吊销状态未在线检查。";
            }
            catch (Exception ex)
            {
                r.SignatureStatus = ArchiveSignatureStatus.Error;
                r.SignatureText = ArchiveSignatureStatus.Display(r.SignatureStatus);
                r.SignatureDetail = "签名证书无法解析：" + ex.Message;
                return;
            }

            // 1) 验签（签名覆盖的是清单摘要的 32 字节）
            try
            {
                using (var rsa = cert.GetRSAPublicKey())
                {
                    if (rsa == null) { SetInvalid(r, "签名证书公钥不是 RSA 密钥。"); return; }
                    byte[] sig = Convert.FromBase64String(sf.SignatureBase64 ?? string.Empty);
                    byte[] digestBytes = HexToBytes(sf.ManifestDigest);
                    if (digestBytes == null || digestBytes.Length != 32) { SetInvalid(r, "签名摘要格式无效。"); return; }
                    bool ok = rsa.VerifyData(digestBytes, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    if (!ok) { SetInvalid(r, "签名验证失败：签名与清单摘要不匹配（签名被篡改或证书不匹配）。"); return; }
                }
            }
            catch (Exception ex)
            {
                SetInvalid(r, "签名验证异常：" + ex.Message);
                return;
            }

            // 2) 证书有效期
            DateTime now = _time != null ? _time.UtcNow : DateTime.UtcNow;
            if (now < cert.NotBefore.ToUniversalTime() || now > cert.NotAfter.ToUniversalTime())
            {
                r.SignatureStatus = ArchiveSignatureStatus.Expired;
                r.SignatureText = ArchiveSignatureStatus.Display(r.SignatureStatus);
                r.SignatureDetail = "签名本身有效，但证书不在有效期内（" + r.CertNotBefore + " ~ " + r.CertNotAfter + "，当前 " + now.ToString("yyyy-MM-dd HH:mm:ss") + " UTC）。吊销状态未在线检查。";
                return;
            }

            // 3) 信任链（系统信任存储 + 受信任证书目录/显式信任锚；离线不检查吊销）
            var chainCerts = new List<X509Certificate2>();
            if (sf.CertificateChainBase64 != null)
            {
                foreach (var b64 in sf.CertificateChainBase64)
                {
                    try { chainCerts.Add(new X509Certificate2(Convert.FromBase64String(b64))); } catch { }
                }
            }
            var trusted = LoadTrustedCerts();
            bool systemTrusted = false;
            bool pinnedTrusted = false;
            string chainReason = null;
            try
            {
                using (var chain = new X509Chain())
                {
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                    chain.ChainPolicy.UrlRetrievalTimeout = new TimeSpan(0, 0, 0, 0);
                    foreach (var c in chainCerts) chain.ChainPolicy.ExtraStore.Add(c);
                    foreach (var c in trusted) chain.ChainPolicy.ExtraStore.Add(c);
                    systemTrusted = chain.Build(cert);
                    if (!systemTrusted)
                    {
                        var bad = chain.ChainStatus.Where(s => s.Status != X509ChainStatusFlags.NoError).Select(s => s.Status.ToString()).Distinct().ToList();
                        chainReason = bad.Count > 0 ? string.Join(",", bad) : "Unknown";
                        bool incomplete = chain.ChainStatus.Any(s => (s.Status & X509ChainStatusFlags.PartialChain) != 0 || (s.Status & X509ChainStatusFlags.NotSignatureValid) != 0);
                        if (!incomplete)
                        {
                            foreach (var el in chain.ChainElements)
                            {
                                if (trusted.Any(t => string.Equals(t.Thumbprint, el.Certificate.Thumbprint, StringComparison.OrdinalIgnoreCase)))
                                {
                                    pinnedTrusted = true;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                chainReason = ex.Message;
            }
            if (systemTrusted || pinnedTrusted)
            {
                r.SignatureStatus = ArchiveSignatureStatus.Valid;
                r.SignatureText = ArchiveSignatureStatus.Display(r.SignatureStatus);
                r.SignatureDetail = "签名有效，证书链受信任（" + (systemTrusted ? "系统证书信任" : "受信任证书目录/信任锚") + "）。签名证书：" + cert.Subject +
                                    "（指纹 " + cert.Thumbprint + "）；有效期至 " + r.CertNotAfter + "；吊销状态未在线检查。";
                return;
            }
            r.SignatureStatus = ArchiveSignatureStatus.Untrusted;
            r.SignatureText = ArchiveSignatureStatus.Display(r.SignatureStatus);
            r.SignatureDetail = "签名数学上有效，但证书不受信任或证书链不完整（" + chainReason + "）。可将公司根证书/签名证书（仅公钥）放入数据目录 TrustedCerts/ 后重新验证；吊销状态未在线检查。";
        }

        private void SetInvalid(ArchiveVerifyResult r, string detail)
        {
            r.SignatureStatus = ArchiveSignatureStatus.Invalid;
            r.SignatureText = ArchiveSignatureStatus.Display(r.SignatureStatus);
            r.SignatureDetail = detail;
        }

        private static byte[] HexToBytes(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0) return null;
            try
            {
                var bytes = new byte[hex.Length / 2];
                for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                return bytes;
            }
            catch
            {
                return null;
            }
        }

        private List<X509Certificate2> LoadTrustedCerts()
        {
            var list = new List<X509Certificate2>();
            if (_options != null && _options.ExtraTrustedRoots != null) list.AddRange(_options.ExtraTrustedRoots);
            try
            {
                string dir = _paths != null ? _paths.TrustedCertsDir : null;
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    foreach (var f in Directory.GetFiles(dir))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext != ".cer" && ext != ".crt" && ext != ".der" && ext != ".pem") continue;
                        try { list.Add(new X509Certificate2(File.ReadAllBytes(f))); } catch { }
                    }
                }
            }
            catch
            {
            }
            return list;
        }

        private void Finish(ArchiveVerifyResult r)
        {
            r.IntegrityOk = r.Problems.Count == 0;
            r.IntegrityText = r.IntegrityOk
                ? "完整性校验通过（" + r.Files.Count + " 个文件，SHA-256 与清单一致）"
                : "完整性校验失败（" + r.Problems.Count + " 项问题）：" + r.Problems[0];
            if (string.IsNullOrEmpty(r.SignatureText)) r.SignatureText = ArchiveSignatureStatus.Display(r.SignatureStatus);
        }
    }
}
