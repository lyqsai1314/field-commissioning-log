using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FieldCommissioningLog.Helpers;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// 可插拔归档签名接口：对“规范化清单摘要”（manifest.json 字节的 SHA-256，32 字节）做数字签名。
    /// 私钥只存在于公司证书设施 / 受控 Windows 证书存储 / 受控签名环境中，不进 EXE、源码、普通配置或归档包。
    /// </summary>
    public interface IArchiveSigner
    {
        bool IsConfigured { get; }
        string DisplayName { get; }
        /// <summary>对摘要签名；返回签名文件（含证书与签名元数据）。未配置或失败时抛出异常，由调用方决定降级为未提供签名。</summary>
        ArchiveSignatureFile Sign(byte[] manifestDigest, DateTime signedAtUtc);
    }

    /// <summary>未配置签名证书：不做数字签名（仅哈希完整性）。</summary>
    public sealed class NullArchiveSigner : IArchiveSigner
    {
        public bool IsConfigured { get { return false; } }
        public string DisplayName { get { return "未配置签名证书（仅哈希完整性）"; } }
        public ArchiveSignatureFile Sign(byte[] manifestDigest, DateTime signedAtUtc)
        {
            throw new InvalidOperationException("未配置归档签名证书。");
        }
    }

    /// <summary>基于已取得私钥的 X509Certificate2 的签名器（RSA-SHA256 / PKCS#1 v1.5）。</summary>
    public sealed class CertificateArchiveSigner : IArchiveSigner
    {
        private readonly X509Certificate2 _cert;
        private readonly string _signedBy;

        public CertificateArchiveSigner(X509Certificate2 cert, string signedBy = null)
        {
            if (cert == null) throw new ArgumentNullException(nameof(cert));
            _cert = cert;
            _signedBy = signedBy ?? string.Empty;
        }

        public X509Certificate2 Certificate { get { return _cert; } }
        public bool IsConfigured { get { return true; } }
        public string DisplayName { get { return _cert.Subject; } }

        public ArchiveSignatureFile Sign(byte[] manifestDigest, DateTime signedAtUtc)
        {
            if (manifestDigest == null || manifestDigest.Length != 32) throw new ArgumentException("manifestDigest 必须为 32 字节 SHA-256 摘要。", nameof(manifestDigest));
            if (!_cert.HasPrivateKey) throw new InvalidOperationException("签名证书不包含私钥，无法签名。");
            if (signedAtUtc < _cert.NotBefore.ToUniversalTime() || signedAtUtc > _cert.NotAfter.ToUniversalTime())
                throw new InvalidOperationException("签名证书不在有效期内（" + _cert.NotBefore.ToString("yyyy-MM-dd") + " ~ " + _cert.NotAfter.ToString("yyyy-MM-dd") + "），拒绝签名。");

            using (var rsa = _cert.GetRSAPrivateKey())
            {
                if (rsa == null) throw new InvalidOperationException("签名证书私钥不是 RSA 密钥。");
                byte[] sig = rsa.SignData(manifestDigest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var file = new ArchiveSignatureFile
                {
                    ManifestDigest = Sha256Helper.ToHex(manifestDigest),
                    SignatureBase64 = Convert.ToBase64String(sig),
                    CertificateBase64 = Convert.ToBase64String(_cert.RawData),
                    SignerSubject = _cert.Subject,
                    SignerThumbprint = _cert.Thumbprint,
                    NotBeforeUtc = _cert.NotBefore.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    NotAfterUtc = _cert.NotAfter.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    SignedAtUtc = signedAtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    SignedBy = _signedBy
                };
                // 证书链：仅收集可构建到的上级证书（公开证书，不含私钥）
                try
                {
                    using (var chain = new X509Chain())
                    {
                        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllFlags;
                        chain.Build(_cert);
                        foreach (var el in chain.ChainElements)
                        {
                            if (!string.Equals(el.Certificate.Thumbprint, _cert.Thumbprint, StringComparison.OrdinalIgnoreCase))
                            {
                                file.CertificateChainBase64.Add(Convert.ToBase64String(el.Certificate.RawData));
                            }
                        }
                    }
                }
                catch
                {
                    // 链收集失败不影响签名本身；验证端会按“不受信任/链不完整”报告
                }
                return file;
            }
        }
    }

    /// <summary>
    /// 从 Windows 证书存储按指纹查找带私钥证书的签名器（仅公钥指纹记录在配置中；
    /// 私钥由 Windows 证书存储/受控签名环境管理，不写入配置、EXE 或归档）。
    /// </summary>
    public sealed class WindowsStoreArchiveSigner : IArchiveSigner
    {
        private readonly string _thumbprint;
        private readonly StoreLocation _location;
        private readonly X509Certificate2 _cert;

        public WindowsStoreArchiveSigner(string thumbprint, string storeName)
        {
            _thumbprint = (thumbprint ?? string.Empty).Replace(" ", string.Empty).Trim();
            _location = string.Equals(storeName, "LocalMachine", StringComparison.OrdinalIgnoreCase) ? StoreLocation.LocalMachine : StoreLocation.CurrentUser;
            if (_thumbprint.Length == 0) return;
            try
            {
                using (var store = new X509Store(StoreName.My, _location))
                {
                    store.Open(OpenFlags.OpenExistingOnly | OpenFlags.ReadOnly);
                    foreach (var c in store.Certificates)
                    {
                        if (string.Equals(c.Thumbprint, _thumbprint, StringComparison.OrdinalIgnoreCase))
                        {
                            _cert = c;
                            break;
                        }
                    }
                }
                if (_cert != null && !_cert.HasPrivateKey) _cert = null;
            }
            catch
            {
                _cert = null;
            }
        }

        public bool IsConfigured { get { return _cert != null; } }
        public string ConfiguredThumbprint { get { return _thumbprint; } }
        public string DisplayName { get { return _cert != null ? _cert.Subject : "未找到配置的签名证书或私钥（仅哈希完整性）"; } }

        public ArchiveSignatureFile Sign(byte[] manifestDigest, DateTime signedAtUtc)
        {
            if (_cert == null) throw new InvalidOperationException("未找到可用的签名证书（指纹 " + _thumbprint + "，存储 " + _location + "\\My，需包含私钥）。");
            return new CertificateArchiveSigner(_cert).Sign(manifestDigest, signedAtUtc);
        }
    }
}
