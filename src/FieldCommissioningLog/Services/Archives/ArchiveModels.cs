using System;
using System.Collections.Generic;

namespace FieldCommissioningLog.Services
{
    /// <summary>.fclogx 归档格式常量。</summary>
    public static class ArchiveFormat
    {
        public const string Extension = ".fclogx";
        public const string FormatVersion = "1.0";
        public const string SoftwareName = "现场调试台账";
        public const string SoftwareVersion = "V1.0";
        public const string ManifestPath = "manifest.json";
        public const string IntegrityPath = "integrity.json";
        public const string SigningPath = "signing/signature.json";
        public const string ReportPath = "report.pdf";
        public const string SignatureMetaPath = "signature/metadata.json";
        public const string SignaturePngPath = "signature/signature.png";

        /// <summary>防止 ZIP 解压炸弹的上限（超过即拒绝，不写入磁盘）。</summary>
        public const int MaxEntries = 20000;
        public const long MaxSingleEntryBytes = 256L * 1024 * 1024;
        public const long MaxTotalUncompressedBytes = 1024L * 1024 * 1024;
    }

    public sealed class ArchiveFileEntry
    {
        public string Path { get; set; }
        public long Length { get; set; }
        public string Sha256 { get; set; }
    }

    public sealed class ArchiveExporter
    {
        public string UserId { get; set; }
        public string Name { get; set; }
        public string EmployeeNo { get; set; }
    }

    public sealed class ArchiveSoftware
    {
        public string Name { get; set; }
        public string Version { get; set; }
    }

    public sealed class ArchiveAttachmentRef
    {
        public string EntryPath { get; set; }
        public string FileName { get; set; }
        public bool Missing { get; set; }
        public string Sha256 { get; set; }
        public long Length { get; set; }
        public string LinkText { get; set; }
        public string AddedByText { get; set; }
        public string TimeText { get; set; }
    }

    /// <summary>manifest.json：归档 ID、格式版本、任务编号、导出时间/人员、软件版本、文件清单。</summary>
    public sealed class ArchiveManifest
    {
        public string FormatVersion { get; set; }
        public string ArchiveId { get; set; }
        public string TaskId { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public string ArchiveNo { get; set; }
        public int ReportVersion { get; set; }
        public bool Signed { get; set; }
        public string ExportTimeUtc { get; set; }
        public string ExportTimeText { get; set; }
        public ArchiveExporter ExportedBy { get; set; }
        public ArchiveSoftware Software { get; set; }
        public int FileCount { get; set; }
        public List<ArchiveFileEntry> Files { get; set; }
        public List<ArchiveAttachmentRef> Attachments { get; set; }

        public ArchiveManifest()
        {
            Files = new List<ArchiveFileEntry>();
            Attachments = new List<ArchiveAttachmentRef>();
        }
    }

    /// <summary>integrity.json：相对路径、长度、SHA-256（按路径确定性排序）。</summary>
    public sealed class ArchiveIntegrity
    {
        public string FormatVersion { get; set; }
        public string Algorithm { get; set; }
        public string GeneratedAtUtc { get; set; }
        public int FileCount { get; set; }
        public List<ArchiveFileEntry> Files { get; set; }

        public ArchiveIntegrity()
        {
            Files = new List<ArchiveFileEntry>();
        }
    }

    /// <summary>signing/signature.json：对规范化清单摘要的证书数字签名及证书链/元数据（可选）。</summary>
    public sealed class ArchiveSignatureFile
    {
        public string Type { get; set; }
        public string DigestAlgorithm { get; set; }
        public string SignatureAlgorithm { get; set; }
        public string ManifestDigest { get; set; }
        public string SignatureBase64 { get; set; }
        public string CertificateBase64 { get; set; }
        public List<string> CertificateChainBase64 { get; set; }
        public string SignerSubject { get; set; }
        public string SignerThumbprint { get; set; }
        public string NotBeforeUtc { get; set; }
        public string NotAfterUtc { get; set; }
        public string SignedAtUtc { get; set; }
        public string SignedBy { get; set; }

        public ArchiveSignatureFile()
        {
            Type = "FclogxSignatureV1";
            DigestAlgorithm = "SHA-256";
            SignatureAlgorithm = "RSA-PKCS1-SHA256";
            CertificateChainBase64 = new List<string>();
        }
    }

    /// <summary>signature/metadata.json：手写签名图像及元数据（未签署时 isSigned=false）。</summary>
    public sealed class ArchiveHandSignatureMeta
    {
        public bool IsSigned { get; set; }
        public string SignatureId { get; set; }
        public string SignerUserId { get; set; }
        public string SignerName { get; set; }
        public string SignerEmployeeNo { get; set; }
        public string SignedAtTimeText { get; set; }
        public int ReportVersion { get; set; }
        public string SnapshotSha256 { get; set; }
        public string SignatureFile { get; set; }
        public string StatusText { get; set; }
        public string Note { get; set; }
    }

    /// <summary>签名验证状态（分层展示：哈希完整性 与 可信来源签名 分开）。</summary>
    public static class ArchiveSignatureStatus
    {
        public const string NotProvided = "NotProvided";
        public const string Valid = "Valid";
        public const string Invalid = "Invalid";
        public const string Untrusted = "Untrusted";
        public const string Expired = "Expired";
        public const string Error = "Error";

        public static string Display(string status)
        {
            switch (status)
            {
                case Valid: return "可信来源签名：有效";
                case Invalid: return "可信来源签名：无效";
                case Untrusted: return "可信来源签名：证书不受信任";
                case Expired: return "可信来源签名：证书已过期或尚未生效";
                case Error: return "可信来源签名：验证失败";
                default: return "可信来源签名：未提供";
            }
        }
    }

    public sealed class ArchiveVerifyOptions
    {
        /// <summary>额外信任锚（例如公司根证书/签名证书）；仅公钥证书，无任何私钥。</summary>
        public List<System.Security.Cryptography.X509Certificates.X509Certificate2> ExtraTrustedRoots { get; } = new List<System.Security.Cryptography.X509Certificates.X509Certificate2>();
        /// <summary>防 ZIP 解压炸弹的限制（默认取 ArchiveFormat 常量；测试可调小以验证拒绝逻辑）。</summary>
        public int MaxEntries { get; set; } = ArchiveFormat.MaxEntries;
        public long MaxSingleEntryBytes { get; set; } = ArchiveFormat.MaxSingleEntryBytes;
        public long MaxTotalUncompressedBytes { get; set; } = ArchiveFormat.MaxTotalUncompressedBytes;
    }
}
