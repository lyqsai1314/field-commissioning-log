using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    public static class ArchiveTests
    {
        private const string OnePixelPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("归档 .fclogx：结构完整（manifest/task/checklist/history/members/updates/issues/attachments/report.pdf/signature/integrity），哈希通过，无证书→未提供签名", Archive_Export_Structure));
            list.Add(new KeyValuePair<string, Action>("归档 .fclogx：手写签名导出包含签名图像/元数据，报告版本与签名记录一致", Archive_Signed_HandSignature));
            list.Add(new KeyValuePair<string, Action>("归档 .fclogx：篡改检测（修改文件/新增文件/删除文件/重复路径/修改 manifest）", Archive_Tamper_Detection));
            list.Add(new KeyValuePair<string, Action>("归档 .fclogx：拒绝绝对路径、目录穿越、ZIP 解压炸弹与不支持的格式版本", Archive_PathTraversal_Bomb_Version));
            list.Add(new KeyValuePair<string, Action>("归档 .fclogx：证书签名验证状态（未提供/不受信任/受信任有效/过期/签名篡改/清单摘要不一致）", Archive_CertSignature_Statuses));
            list.Add(new KeyValuePair<string, Action>("归档 .fclogx：导入为新任务副本不改变原归档（新 UUID/未记录状态/原任务不变/重复导入顺延编号）", Archive_ImportCopy_ReadOnly));
        }

        private sealed class Fix
        {
            public User U;
            public string Sid;
            public string TaskId;
            public string PdfPath;
            public ReportExport Export;
            public ReportData Data;
            public string ArchivePath;
            public ArchiveExportResult Archive;
            public ArchiveVerifyResult Verify;
        }

        private static Fix CreateFix(TestEnv env, bool handSigned, IArchiveSigner signer = null)
        {
            var u = env.NewUserAndLogin("张三", "E8001", "工程部", "调试工程师");
            string taskId = TestData.CreateTask(env, u.user, u.sessionId, "AR-001", "归档测试任务", "V1",
                TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"),
                TestData.RowSpec("SW-002", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工"));
            var items = env.S.Tasks.ListItems(taskId);
            env.Clock.Advance(TimeSpan.FromMinutes(1));
            env.S.Execution.SetStatus(u.user, u.sessionId, items[0].TaskItemId, ItemStatus.Completed, "完成", false);
            env.Clock.Advance(TimeSpan.FromMinutes(1));
            env.S.Execution.AddReview(u.user, u.sessionId, items[0].TaskItemId, ReviewResults.Pass, "复核通过", false);

            string png = Path.Combine(env.Root, "photo.png");
            File.WriteAllBytes(png, Convert.FromBase64String(OnePixelPngBase64));
            env.S.Attachments.AddAttachment(u.user, u.sessionId, taskId, png, items[0].TaskItemId, null, null, "现场照片");
            string log = Path.Combine(env.Root, "plc.log");
            File.WriteAllText(log, "line1\nline2");
            env.S.Attachments.AddAttachment(u.user, u.sessionId, taskId, log, null, null, null, "日志");

            var iss = env.S.Issues.CreateIssue(u.user, u.sessionId, taskId, items[1].TaskItemId, "问题一", "描述", "张三");
            env.S.Issues.AddProcess(u.user, u.sessionId, iss.IssueId, "处理");
            env.Clock.Advance(TimeSpan.FromMinutes(1));
            env.S.Execution.AddManualItem(u.user, u.sessionId, taskId, "现场新增条目", "安全", "电工", "", true, "", "");
            string src = Path.Combine(env.Root, "pkg.bin");
            File.WriteAllText(src, "firmware");
            env.S.Updates.Add(u.user, u.sessionId, taskId, new SoftwareUpdate
            {
                SoftwareName = "PLC 程序", OldVersion = "1.0", NewVersion = "2.0", UpdateContent = "升级", Result = "成功", Remark = ""
            }, src);

            if (signer != null) env.S.Archives.Signer = signer;

            string pdfPath;
            ReportData data;
            ReportExport exp;
            if (handSigned)
            {
                var prev = env.S.Reports.BuildPreview(taskId, u.user, "ARC-AR-001");
                byte[] sigPng = Convert.FromBase64String(OnePixelPngBase64);
                exp = env.S.Reports.ExportSigned(taskId, u.user, "ARC-AR-001", u.sessionId, sigPng, prev.SnapshotSha256, out pdfPath, out data);
            }
            else
            {
                exp = env.S.Reports.Export(taskId, u.user, "ARC-AR-001", u.sessionId, out pdfPath, out data);
            }
            var ar = env.S.Archives.Export(taskId, exp, pdfPath, data, u.user, u.sessionId);
            var verify = env.S.Archives.Verify(ar.FilePath);
            return new Fix { U = u.user, Sid = u.sessionId, TaskId = taskId, PdfPath = pdfPath, Export = exp, Data = data, ArchivePath = ar.FilePath, Archive = ar, Verify = verify };
        }

        private static Dictionary<string, byte[]> ReadZip(string path)
        {
            var d = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/")) continue;
                    using (var s = e.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        d[e.FullName] = ms.ToArray();
                    }
                }
            }
            return d;
        }

        private static string WriteZip(string dir, string name, IEnumerable<KeyValuePair<string, byte[]>> entries, bool allowDuplicates = false)
        {
            string path = Path.Combine(dir, name);
            if (File.Exists(path)) File.Delete(path);
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var kv in entries)
                {
                    var e = zip.CreateEntry(kv.Key, CompressionLevel.Optimal);
                    using (var s = e.Open()) s.Write(kv.Value, 0, kv.Value.Length);
                }
            }
            return path;
        }

        private static X509Certificate2 CreateTestCert(string subject, DateTimeOffset notBefore, DateTimeOffset notAfter)
        {
            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=" + subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, false));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
                using (var tmp = req.CreateSelfSigned(notBefore, notAfter))
                {
                    byte[] pfx = tmp.Export(X509ContentType.Pfx, "test");
                    return new X509Certificate2(pfx, "test", X509KeyStorageFlags.Exportable);
                }
            }
        }

        private static void Archive_Export_Structure()
        {
            using (var env = new TestEnv())
            {
                var fx = CreateFix(env, false);
                var v = fx.Verify;
                AssertEx.True(v.IntegrityOk, "归档完整性校验应通过：" + v.IntegrityText);
                AssertEx.Equal(0, v.Problems.Count);
                AssertEx.Equal(ArchiveFormat.FormatVersion, v.FormatVersion);
                AssertEx.Equal(ArchiveSignatureStatus.NotProvided, v.SignatureStatus, "未配置证书时签名状态应为未提供");
                AssertEx.Contains("未提供", v.SignatureText);
                AssertEx.True(v.Files.ContainsKey(ArchiveFormat.ManifestPath));
                AssertEx.True(v.Files.ContainsKey(ArchiveFormat.IntegrityPath));
                var names = v.Files.Keys.ToList();
                foreach (var need in new[] { "manifest.json", "task.json", "checklist.json", "history.json", "members.json", "updates.json", "issues.json", "report.pdf", "integrity.json", "signature/metadata.json" })
                {
                    AssertEx.True(names.Contains(need), "归档缺少条目：" + need);
                }
                AssertEx.True(names.Any(n => n.StartsWith("attachments/")), "应包含附件原件");
                AssertEx.False(names.Any(n => n.StartsWith("signing/")), "无证书时不得伪造 signing 文件");
                AssertEx.True(v.Manifest != null && v.Manifest.Files.Count >= 9, "manifest 文件清单应包含全部载荷");
                AssertEx.Equal(fx.Data.SnapshotSha256, v.HandSignatureMeta.SnapshotSha256, "签名元数据应绑定报告快照摘要");
                AssertEx.False(v.HandSignatureMeta.IsSigned, "无手写签名应标记未签署");
                AssertEx.Equal("未签署", v.HandSignatureMeta.StatusText);

                // 报告字节逐字节一致
                AssertEx.Equal(Sha256Helper.ComputeFile(fx.PdfPath), Sha256Helper.ComputeBytes(v.ReportPdf), "归档内 report.pdf 应与正式 PDF 一致");
                var task = JsonHelper.Deserialize<ArchiveTaskPayload>(v.TaskJson);
                AssertEx.Equal("AR-001", task.TaskNo);
                AssertEx.Equal(fx.Export.ReportVersion, task.ReportVersion);
                var checklist = JsonHelper.Deserialize<ArchiveChecklistPayload>(v.ChecklistJson);
                AssertEx.True(checklist.Items.Count >= 3, "清单应包含现有条目");
                AssertEx.True(checklist.TaskItems.Any(i => i.ItemName == "现场新增条目"), "清单应保留手动新增条目");
                var history = JsonHelper.Deserialize<ArchiveHistoryPayload>(v.HistoryJson);
                AssertEx.True(history.Events.Count >= 2, "历史应包含导入/状态/手动新增等事件");
                AssertEx.True(history.Reviews.Count == 1, "历史应包含复核记录");
                var issues = JsonHelper.Deserialize<ArchiveIssuesPayload>(v.IssuesJson);
                AssertEx.True(issues.Issues.Count == 1 && issues.Issues[0].Logs.Count >= 2, "问题整改及处理历史应完整");
                var updates = JsonHelper.Deserialize<ArchiveUpdatesPayload>(v.UpdatesJson);
                AssertEx.Equal(1, updates.Updates.Count);
                var members = JsonHelper.Deserialize<ArchiveMembersPayload>(v.MembersJson);
                AssertEx.True(members.Participants.Count >= 1);

                // 本机登记 + 审计
                var recs = env.S.Archives.ListByTask(fx.TaskId);
                AssertEx.Equal(1, recs.Count);
                AssertEx.True(recs[0].IntegrityOk);
                AssertEx.Equal(ArchiveSignatureStatus.NotProvided, recs[0].SignatureStatus);
                AssertEx.Equal(Sha256Helper.ComputeBytes(v.Files["manifest.json"]), recs[0].ManifestSha256);
                AssertEx.Equal(Sha256Helper.ComputeFile(fx.ArchivePath), recs[0].ArchiveSha256);
                AssertEx.Equal(1L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'ExportArchive';")));
            }
        }

        private static void Archive_Signed_HandSignature()
        {
            using (var env = new TestEnv())
            {
                var fx = CreateFix(env, true);
                var v = fx.Verify;
                AssertEx.True(v.IntegrityOk, v.IntegrityText);
                AssertEx.True(fx.Export.SignatureId != null, "导出应带签名记录");
                AssertEx.True(v.HandSignatureMeta.IsSigned);
                AssertEx.Equal(fx.Export.SignatureId, v.HandSignatureMeta.SignatureId);
                AssertEx.Equal("张三", v.HandSignatureMeta.SignerName);
                AssertEx.Equal("E8001", v.HandSignatureMeta.SignerEmployeeNo);
                AssertEx.Equal(fx.Export.ReportVersion, v.HandSignatureMeta.ReportVersion);
                AssertEx.Equal("已签署（现场手写确认）", v.HandSignatureMeta.StatusText);
                AssertEx.True(v.Files.ContainsKey(ArchiveFormat.SignaturePngPath), "应包含手写签名图像");
                AssertEx.Equal(Convert.ToBase64String(Convert.FromBase64String(OnePixelPngBase64)), Convert.ToBase64String(v.Files[ArchiveFormat.SignaturePngPath]));
                AssertEx.True(v.Manifest.Signed, "manifest 应标记手写签署");
                AssertEx.Equal(Sha256Helper.ComputeFile(fx.PdfPath), Sha256Helper.ComputeBytes(v.ReportPdf));

                var sig = env.S.Db.Read(c => ReportSignatureRepository.GetById(c, null, fx.Export.SignatureId));
                AssertEx.True(sig != null, "应写入 report_signatures 记录");
                AssertEx.Equal(fx.Export.ExportId, sig.ReportExportId);
                AssertEx.Equal(fx.U.UserId, sig.UserId);
                AssertEx.True(sig.Png != null && sig.Png.Length > 0, "签名记录应保存笔迹 PNG");
                AssertEx.Equal(fx.Data.SnapshotSha256, sig.SnapshotSha256, "签名记录应绑定预览数据摘要");
                AssertEx.Equal(fx.Export.ReportVersion, sig.ReportVersion);
            }
        }

        private static void Archive_Tamper_Detection()
        {
            using (var env = new TestEnv())
            {
                var fx = CreateFix(env, true);
                var baseFiles = ReadZip(fx.ArchivePath);
                string work = Path.Combine(env.Root, "tamper");
                Directory.CreateDirectory(work);
                var verifier = new ArchiveVerifier(env.S.Paths, env.S.Time);

                // 1) 修改 report.pdf 内容（长度不变也检测）
                var mod = baseFiles.ToDictionary(k => k.Key, k => (byte[])k.Value.Clone());
                mod["report.pdf"] = mod["report.pdf"].Concat(new byte[] { 0x0A }).ToArray();
                var r1 = verifier.Verify(WriteZip(work, "t_mod.pdf.fclogx", mod));
                AssertEx.False(r1.IntegrityOk, "修改文件内容应失败");
                AssertEx.True(r1.Problems.Any(p => p.Contains("report.pdf")), "问题应指向 report.pdf");

                // 2) 新增额外文件
                var add = baseFiles.ToDictionary(k => k.Key, k => (byte[])k.Value.Clone());
                add["extra/evil.txt"] = Encoding.UTF8.GetBytes("injected");
                var r2 = verifier.Verify(WriteZip(work, "t_add.fclogx", add));
                AssertEx.False(r2.IntegrityOk);
                AssertEx.True(r2.Problems.Any(p => p.Contains("额外文件")), "新增文件应被识别为额外文件");

                // 3) 删除文件
                var del = baseFiles.ToDictionary(k => k.Key, k => (byte[])k.Value.Clone());
                del.Remove("task.json");
                var r3 = verifier.Verify(WriteZip(work, "t_del.fclogx", del));
                AssertEx.False(r3.IntegrityOk);
                AssertEx.True(r3.Problems.Any(p => p.Contains("文件缺失")), "删除文件应被识别为缺失");

                // 4) 重复路径（ZIP 中写入两个同名条目）
                string dup = Path.Combine(work, "t_dup.fclogx");
                if (File.Exists(dup)) File.Delete(dup);
                using (var fs = new FileStream(dup, FileMode.CreateNew, FileAccess.ReadWrite))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    foreach (var kv in baseFiles)
                    {
                        var e = zip.CreateEntry(kv.Key);
                        using (var s = e.Open()) s.Write(kv.Value, 0, kv.Value.Length);
                    }
                    var dupEntry = zip.CreateEntry("task.json");
                    using (var s = dupEntry.Open()) s.Write(new byte[] { 1, 2, 3 }, 0, 3);
                }
                var r4 = verifier.Verify(dup);
                AssertEx.False(r4.IntegrityOk);
                AssertEx.True(r4.Problems.Any(p => p.Contains("重复路径")), "重复路径应被拒绝");

                // 5) 修改 manifest.json（清单被改 → 哈希与完整性清单不一致）
                var mm = baseFiles.ToDictionary(k => k.Key, k => (byte[])k.Value.Clone());
                mm["manifest.json"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(mm["manifest.json"]) + " ");
                var r5 = verifier.Verify(WriteZip(work, "t_manifest.fclogx", mm));
                AssertEx.False(r5.IntegrityOk);
                AssertEx.True(r5.Problems.Any(p => p.Contains("manifest.json")), "修改 manifest 应被检测");

                // 原归档仍通过（未受影响）
                var ok = verifier.Verify(fx.ArchivePath);
                AssertEx.True(ok.IntegrityOk, "原归档应保持完整");
            }
        }

        private static void Archive_PathTraversal_Bomb_Version()
        {
            using (var env = new TestEnv())
            {
                var fx = CreateFix(env, false);
                var baseFiles = ReadZip(fx.ArchivePath);
                string work = Path.Combine(env.Root, "evil");
                Directory.CreateDirectory(work);

                // 路径校验工具函数
                string reason;
                AssertEx.True(ArchiveVerifier.NormalizeEntryPath("/etc/passwd", out reason) == null, "绝对路径应拒绝");
                AssertEx.True(ArchiveVerifier.NormalizeEntryPath("C:/Windows/x", out reason) == null, "盘符路径应拒绝");
                AssertEx.True(ArchiveVerifier.NormalizeEntryPath("../evil.txt", out reason) == null, "目录穿越应拒绝");
                AssertEx.True(ArchiveVerifier.NormalizeEntryPath("a/../../evil.txt", out reason) == null, "嵌套穿越应拒绝");
                AssertEx.True(ArchiveVerifier.NormalizeEntryPath("a\\..\\evil.txt", out reason) == null, "反斜杠穿越应拒绝");
                AssertEx.Equal("a/b.txt", ArchiveVerifier.NormalizeEntryPath("a/b.txt", out reason));

                // 含恶意路径条目的 ZIP
                var bad = baseFiles.ToDictionary(k => k.Key, k => (byte[])k.Value.Clone());
                bad["../evil.txt"] = Encoding.UTF8.GetBytes("x");
                bad["/abs.txt"] = Encoding.UTF8.GetBytes("x");
                var r1 = new ArchiveVerifier(env.S.Paths, env.S.Time).Verify(WriteZip(work, "t_path.fclogx", bad));
                AssertEx.False(r1.IntegrityOk);
                AssertEx.True(r1.Problems.Any(p => p.Contains("路径异常")), "路径异常条目应被拒绝并报告");
                AssertEx.False(r1.Files.ContainsKey("../evil.txt") || r1.Files.ContainsKey("evil.txt"), "恶意条目不得进入已读取文件集合");

                // ZIP 解压炸弹防护（缩小限制验证拒绝逻辑）
                var tiny = new ArchiveVerifyOptions { MaxEntries = 3, MaxSingleEntryBytes = 128, MaxTotalUncompressedBytes = 256 };
                var r2 = new ArchiveVerifier(env.S.Paths, env.S.Time, tiny).Verify(fx.ArchivePath);
                AssertEx.False(r2.IntegrityOk);
                AssertEx.True(r2.Problems.Any(p => p.Contains("解压炸弹防护")), "超限归档应被解压炸弹防护拒绝：" + string.Join(";", r2.Problems.Take(3)));

                // 格式版本不受支持（改 manifest 的格式版本并按新内容重算 integrity，使唯一问题是版本）
                var mf = baseFiles.ToDictionary(k => k.Key, k => (byte[])k.Value.Clone());
                var man = JsonHelper.Deserialize<ArchiveManifest>(Encoding.UTF8.GetString(mf["manifest.json"]));
                man.FormatVersion = "9.9";
                mf["manifest.json"] = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(man));
                var integ = JsonHelper.Deserialize<ArchiveIntegrity>(Encoding.UTF8.GetString(mf["integrity.json"]));
                foreach (var fe in integ.Files)
                {
                    if (fe.Path == "manifest.json")
                    {
                        fe.Length = mf["manifest.json"].LongLength;
                        fe.Sha256 = Sha256Helper.ComputeBytes(mf["manifest.json"]);
                    }
                }
                mf["integrity.json"] = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(integ));
                var r3 = new ArchiveVerifier(env.S.Paths, env.S.Time).Verify(WriteZip(work, "t_version.fclogx", mf));
                AssertEx.False(r3.IntegrityOk, "不支持的格式版本必须拒绝");
                AssertEx.True(r3.Problems.Any(p => p.Contains("格式版本不受支持")), "应报告格式版本不受支持：" + string.Join(";", r3.Problems.Take(3)));

                // 非 ZIP / 不存在文件
                string junk = Path.Combine(work, "junk.fclogx");
                File.WriteAllText(junk, "this is not a zip");
                var r4 = new ArchiveVerifier(env.S.Paths, env.S.Time).Verify(junk);
                AssertEx.False(r4.IntegrityOk);
                AssertEx.True(r4.Problems.Any(p => p.Contains("ZIP")), "非 ZIP 容器应被拒绝");
                var r5 = new ArchiveVerifier(env.S.Paths, env.S.Time).Verify(Path.Combine(work, "nope.fclogx"));
                AssertEx.False(r5.IntegrityOk);
                AssertEx.True(r5.Problems.Any(p => p.Contains("不存在")));
            }
        }

        private static void Archive_CertSignature_Statuses()
        {
            using (var env = new TestEnv())
            {
                // 证书有效期基于测试时钟（FakeClock 固定起始时间），避免真实时间推移导致“证书尚未生效”的时间炸弹
                var notBefore = env.Clock.UtcNow.AddDays(-1);
                var notAfter = env.Clock.UtcNow.AddDays(30);
                var cert = CreateTestCert("FieldLog Test Signer", notBefore, notAfter);
                var signer = new CertificateArchiveSigner(cert, "测试签署人");
                var fx = CreateFix(env, true, signer);
                env.S.Archives.Signer = new NullArchiveSigner();
                var v = fx.Verify;
                AssertEx.True(v.IntegrityOk, "含数字签名的归档哈希完整性应通过：" + v.IntegrityText);
                AssertEx.True(v.Files.ContainsKey(ArchiveFormat.SigningPath), "配置证书后应生成 signing/signature.json");
                AssertEx.Equal(ArchiveSignatureStatus.Untrusted, v.SignatureStatus, "未安装受信任根时自签证书应判为不受信任");
                AssertEx.Contains("不受信任", v.SignatureText);
                AssertEx.False(v.RevocationChecked, "离线不检查吊销状态");
                AssertEx.Contains("吊销状态未在线检查", v.SignatureDetail);

                // 配置受信任证书（公钥）后 → 有效
                var opts = new ArchiveVerifyOptions();
                opts.ExtraTrustedRoots.Add(cert);
                var trusted = new ArchiveVerifier(env.S.Paths, env.S.Time, opts).Verify(fx.ArchivePath);
                AssertEx.True(trusted.IntegrityOk);
                AssertEx.Equal(ArchiveSignatureStatus.Valid, trusted.SignatureStatus, "受信任证书应判为有效：" + trusted.SignatureDetail);
                AssertEx.Contains("有效", trusted.SignatureText);
                AssertEx.Contains("吊销状态未在线检查", trusted.SignatureDetail);

                // 签名被篡改（修改 signing/signature.json 的签名值；signing 不在 integrity 清单中，完整性仍通过）
                var files = ReadZip(fx.ArchivePath);
                var sf = JsonHelper.Deserialize<ArchiveSignatureFile>(Encoding.UTF8.GetString(files[ArchiveFormat.SigningPath]));
                byte[] sigBytes = Convert.FromBase64String(sf.SignatureBase64);
                sigBytes[0] ^= 0xFF;
                sf.SignatureBase64 = Convert.ToBase64String(sigBytes);
                files[ArchiveFormat.SigningPath] = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(sf));
                string work = Path.Combine(env.Root, "sig");
                Directory.CreateDirectory(work);
                var tampered = new ArchiveVerifier(env.S.Paths, env.S.Time, opts).Verify(WriteZip(work, "t_sig.fclogx", files));
                AssertEx.True(tampered.IntegrityOk, "仅签名文件被改时哈希完整性清单本身仍一致");
                AssertEx.Equal(ArchiveSignatureStatus.Invalid, tampered.SignatureStatus, "签名被篡改必须判为无效");
                AssertEx.Contains("无效", tampered.SignatureText);

                // 清单摘要与签名不一致（修改 manifest.json → 即便完整性也失败，签名也应判无效）
                var files2 = ReadZip(fx.ArchivePath);
                files2["manifest.json"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files2["manifest.json"]) + "\n");
                var misfit = new ArchiveVerifier(env.S.Paths, env.S.Time, opts).Verify(WriteZip(work, "t_misfit.fclogx", files2));
                AssertEx.Equal(ArchiveSignatureStatus.Invalid, misfit.SignatureStatus, "清单与签名摘要不一致应判无效");
                AssertEx.False(misfit.IntegrityOk);

                // 证书过期：时钟推进到有效期之后
                env.Clock.UtcNow = env.Clock.UtcNow.AddDays(40);
                var expired = new ArchiveVerifier(env.S.Paths, env.S.Time, opts).Verify(fx.ArchivePath);
                AssertEx.True(expired.IntegrityOk);
                AssertEx.Equal(ArchiveSignatureStatus.Expired, expired.SignatureStatus, "证书过期应判为已过期：" + expired.SignatureDetail);
                AssertEx.Contains("过期", expired.SignatureText);
            }
        }

        private static void Archive_ImportCopy_ReadOnly()
        {
            using (var env = new TestEnv())
            {
                var fx = CreateFix(env, true);
                AssertEx.True(fx.Verify.IntegrityOk);
                string shaBefore = Sha256Helper.ComputeFile(fx.ArchivePath);
                var originalItems = env.S.Tasks.ListItems(fx.TaskId);
                int activeExpected = fx.Verify.Files.ContainsKey("checklist.json")
                    ? JsonHelper.Deserialize<ArchiveChecklistPayload>(Encoding.UTF8.GetString(fx.Verify.Files["checklist.json"])).TaskItems.Count(i => i.IsActive)
                    : 0;
                AssertEx.True(activeExpected >= 3, "应至少 3 条有效检查项");

                var res = env.S.ArchiveImport.ImportAsNewTask(fx.Verify, fx.ArchivePath, fx.U, fx.Sid);
                AssertEx.Equal("AR-001-副本", res.TaskNo, "副本应按规则生成新任务编号");
                AssertEx.Contains("归档副本", res.TaskName);
                AssertEx.Equal(activeExpected, res.ItemCount, "应复制全部有效检查项");
                var newItems = env.S.Tasks.ListItems(res.TaskId);
                AssertEx.Equal(activeExpected, newItems.Count);
                AssertEx.True(newItems.All(i => string.IsNullOrEmpty(i.CurrentStatus)), "副本条目状态应为未记录");
                AssertEx.True(newItems.All(i => i.IsActive));
                AssertEx.Equal(activeExpected, newItems.Select(i => i.TaskItemId).Distinct().Count(), "副本条目应使用新 UUID");
                AssertEx.False(newItems.Any(i => originalItems.Any(o => o.TaskItemId == i.TaskItemId)), "不得复用原条目 UUID");
                AssertEx.True(newItems.Any(i => i.CheckCode == "MAN-001" && i.ItemName == "现场新增条目"), "手动新增条目应一并复制为副本条目");
                var newTask = env.S.Tasks.GetTask(res.TaskId);
                AssertEx.Equal("AR-001-副本", newTask.TaskNo);
                AssertEx.Equal("产线A-1号机", newTask.Equipment, "归档副本应恢复设备/机台字段");
                AssertEx.Equal("M200", newTask.NewProductModel, "归档副本应恢复新产品型号");
                AssertEx.Equal("调试", newTask.TaskType, "归档副本应恢复任务类型");
                AssertEx.Equal("V1", newTask.ListVersion, "归档副本应恢复清单版本");
                AssertEx.Equal("制造工程部", newTask.Department, "归档副本应恢复部门");
                AssertEx.True(newTask.Remark.Contains("归档副本"), "任务备注应注明来源归档");
                AssertEx.True(env.S.Tasks.ListEvents(res.TaskId).Count == activeExpected, "每个副本条目应有一条导入事件");
                var batches = env.S.Tasks.ListBatches(res.TaskId);
                AssertEx.Equal(1, batches.Count, "副本应有独立导入批次");
                AssertEx.Equal(fx.Verify.ArchiveSha256, batches[0].SourceFileSha256, "批次应记录来源归档 SHA-256");
                AssertEx.Contains("归档", batches[0].Note);

                // 原归档、原任务未被修改
                AssertEx.Equal(shaBefore, Sha256Helper.ComputeFile(fx.ArchivePath), "导入副本不得修改原归档文件");
                AssertEx.Equal(originalItems.Count, env.S.Tasks.ListItems(fx.TaskId).Count, "原任务条目不得改变");
                AssertEx.Equal(1, env.S.Tasks.ListTasks().Count(t => t.TaskNo == "AR-001"), "原任务仍存在且不变");
                AssertEx.Equal(1L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'ArchiveImportCopy';")));

                // 再次导入：编号顺延
                var res2 = env.S.ArchiveImport.ImportAsNewTask(fx.Verify, fx.ArchivePath, fx.U, fx.Sid);
                AssertEx.Equal("AR-001-副本2", res2.TaskNo, "重复导入应顺延编号且不覆盖已有副本");

                // 完整性未通过：禁止导入
                var bad = fx.Verify;
                bool wasOk = bad.IntegrityOk;
                bad.IntegrityOk = false;
                AssertEx.Throws<InvalidOperationException>(() => env.S.ArchiveImport.ImportAsNewTask(bad, fx.ArchivePath, fx.U, fx.Sid));
                bad.IntegrityOk = wasOk;
            }
        }
    }
}
