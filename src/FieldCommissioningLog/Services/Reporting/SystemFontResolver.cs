using System;
using System.IO;
using PdfSharp.Fonts;

namespace FieldCommissioningLog.Services.Reporting
{
    /// <summary>
    /// PDFsharp 6.2.4 字体解析器：运行时仅从目标机系统字体目录读取中文字体
    /// （优先 Microsoft YaHei：C:\Windows\Fonts\msyh.ttc，其次 SimHei / SimSun），
    /// 对 .ttc 在内存中抽取出单个字体面。绝不将微软雅黑字体文件打包进仓库或发布包。
    /// </summary>
    public sealed class SystemFontResolver : IFontResolver
    {
        public const string FamilyName = "FieldLogSans";
        public const string RegularFaceName = "FieldLogSans-Regular";
        public const string BoldFaceName = "FieldLogSans-Bold";

        private static readonly object Sync = new object();
        private static SystemFontResolver _instance;

        private readonly byte[] _regular;
        private readonly byte[] _bold;

        /// <summary>实际使用的系统字体文件（如 msyh.ttc），用于自检与故障提示。</summary>
        public string RegularSource { get; private set; }
        public string BoldSource { get; private set; }

        public static SystemFontResolver Current
        {
            get
            {
                lock (Sync)
                {
                    if (_instance == null)
                    {
                        var resolver = new SystemFontResolver();
                        GlobalFontSettings.FontResolver = resolver;
                        _instance = resolver;
                    }
                    return _instance;
                }
            }
        }

        private SystemFontResolver()
        {
            _regular = LoadFromSystem(false, out string regularSource);
            RegularSource = regularSource;
            try
            {
                _bold = LoadFromSystem(true, out string boldSource);
                BoldSource = boldSource;
            }
            catch
            {
                // 没有粗体时退回常规面（PDFsharp 仍可绘制，仅不强调）
                _bold = _regular;
                BoldSource = RegularSource;
            }
        }

        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic)
        {
            return new FontResolverInfo(bold ? BoldFaceName : RegularFaceName);
        }

        public byte[] GetFont(string faceName)
        {
            return faceName == BoldFaceName ? _bold : _regular;
        }

        private static byte[] LoadFromSystem(bool bold, out string sourcePath)
        {
            string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (string.IsNullOrEmpty(fontsDir)) fontsDir = @"C:\Windows\Fonts";

            string[] candidates = bold
                ? new[] { "msyhbd.ttc", "msyhbd.ttf", "msyh.ttc", "msyh.ttf", "simhei.ttf", "simsun.ttc" }
                : new[] { "msyh.ttc", "msyh.ttf", "simhei.ttf", "simsun.ttc" };

            foreach (var name in candidates)
            {
                string path = Path.Combine(fontsDir, name);
                if (!File.Exists(path)) continue;
                byte[] raw = File.ReadAllBytes(path);
                if (raw.Length < 1024) continue;
                if (TrueTypeCollection.IsCollection(raw))
                {
                    // 微软雅黑 / 宋体 TTC 的第 0 个面即常规/粗体主字体面
                    byte[] face = TrueTypeCollection.ExtractFace(raw, 0);
                    sourcePath = path;
                    return face;
                }
                sourcePath = path;
                return raw;
            }
            throw new FileNotFoundException("未在系统字体目录找到可用的中文字体（msyh.ttc / simhei.ttf / simsun.ttc）：" + fontsDir);
        }
    }
}
