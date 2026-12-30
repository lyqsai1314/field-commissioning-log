using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Effects;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Views
{
    public partial class ReportPreviewWindow
    {
        private const double PageCapacity = 920.0;
        private StackPanel _curPageRoot;
        private double _curHeight;

        // ===================== 分页容器与导航 =====================

        private void RenderPreview()
        {
            PagesHost.Children.Clear();
            _pages.Clear();
            _sigPad = null;
            _sigStateText = null;
            _curPageRoot = null;
            _curHeight = 0;
            NewPage();
            BuildPreviewPages(_preview.Data);
            _currentPage = 0;
            UpdatePageText();
            PreviewScroll.ScrollToVerticalOffset(0);
        }

        private void NewPage()
        {
            var root = new StackPanel();
            var border = new Border
            {
                Width = 820,
                Background = Res("BrushSurface"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(40, 34, 40, 32),
                Margin = new Thickness(0, 0, 0, 16),
                HorizontalAlignment = HorizontalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Direction = 270, Opacity = 0.08, Color = Color.FromRgb(0x17, 0x2B, 0x4D) }
            };
            border.Child = root;
            PagesHost.Children.Add(border);
            _pages.Add(border);
            _curPageRoot = root;
            _curHeight = 0;
        }

        private void AddBlock(FrameworkElement el, double estimatedHeight)
        {
            if (_curPageRoot.Children.Count > 0 && _curHeight + estimatedHeight > PageCapacity)
            {
                NewPage();
            }
            _curPageRoot.Children.Add(el);
            _curHeight += estimatedHeight;
        }

        private void UpdatePageText()
        {
            int total = Math.Max(1, _pages.Count);
            PageText.Text = "第 " + (_currentPage + 1) + " / " + total + " 页";
            PrevPageBtn.IsEnabled = _currentPage > 0;
            NextPageBtn.IsEnabled = _currentPage < _pages.Count - 1;
        }

        private void ScrollToPage(int index)
        {
            if (_pages.Count == 0) return;
            index = Math.Max(0, Math.Min(_pages.Count - 1, index));
            _currentPage = index;
            UpdatePageText();
            try
            {
                var p = _pages[index].TranslatePoint(new Point(0, 0), PagesHost);
                PreviewScroll.ScrollToVerticalOffset(Math.Max(0, p.Y - 4));
            }
            catch
            {
            }
        }

        private void PrevPage_Click(object sender, RoutedEventArgs e)
        {
            ScrollToPage(_currentPage - 1);
        }

        private void NextPage_Click(object sender, RoutedEventArgs e)
        {
            ScrollToPage(_currentPage + 1);
        }

        private void PreviewScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_pages.Count == 0 || e.VerticalChange == 0) return;
            double offset = PreviewScroll.VerticalOffset + 40;
            int idx = 0;
            for (int i = 0; i < _pages.Count; i++)
            {
                try
                {
                    var p = _pages[i].TranslatePoint(new Point(0, 0), PagesHost);
                    if (p.Y <= offset) idx = i;
                }
                catch
                {
                    break;
                }
            }
            if (idx != _currentPage)
            {
                _currentPage = idx;
                UpdatePageText();
            }
        }

        // ===================== 版式基础元件 =====================

        private void AddTitleBlock(ReportData d)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = "现场调试台账报告",
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res("BrushText")
            });
            sp.Children.Add(new TextBlock
            {
                Text = "完整任务报告（V1.0 归档版） · 任务编号 " + d.TaskNo + " · 报告版本 R" + d.ReportVersion + " · 预览生成于 " + d.ExportTimeText,
                FontSize = 11.5,
                Foreground = Res("BrushTextSecondary"),
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            AddBlock(sp, 66);
        }

        private void AddSection(string title)
        {
            var grid = new Grid { Margin = new Thickness(0, 14, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var bar = new Border { Background = Res("BrushAccent"), VerticalAlignment = VerticalAlignment.Stretch };
            grid.Children.Add(bar);
            var tb = new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res("BrushText"),
                Margin = new Thickness(9, 0, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(tb, 1);
            grid.Children.Add(tb);
            AddBlock(grid, 42);
        }

        private void AddSubHeading(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res("BrushText"),
                Margin = new Thickness(0, 8, 0, 3),
                TextWrapping = TextWrapping.Wrap
            };
            AddBlock(tb, 30);
        }

        private void AddParagraph(string text, double fontSize = 12, bool mono = false)
        {
            var tb = new TextBlock
            {
                Text = text ?? string.Empty,
                FontSize = fontSize,
                Foreground = Res("BrushText"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = fontSize * 1.55,
                Margin = new Thickness(0, 1, 0, 2),
                FontFamily = mono ? (FontFamily)Application.Current.FindResource("MonoFont") : (FontFamily)Application.Current.FindResource("AppFont")
            };
            double h = Math.Max(1, Math.Ceiling(((text ?? string.Empty).Length) / 48.0)) * (fontSize * 1.6) + 6;
            AddBlock(tb, h);
        }

        private static Border CellBorder(FrameworkElement child, bool header)
        {
            return new Border
            {
                BorderBrush = header ? (Brush)Application.Current.FindResource("BrushBorder") : (Brush)Application.Current.FindResource("BrushDividerSoft"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Background = header ? (Brush)Application.Current.FindResource("BrushSurfaceAlt") : Brushes.Transparent,
                Child = child
            };
        }

        private void AddKeyValues(IList<KeyValuePair<string, string>> items)
        {
            if (items == null || items.Count == 0)
            {
                AddParagraph("（无）");
                return;
            }
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            double h = 0;
            for (int i = 0; i < items.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = new TextBlock
                {
                    Text = items[i].Key,
                    FontSize = 11.5,
                    Foreground = Res("BrushTextSecondary"),
                    Margin = new Thickness(0, 5, 8, 5),
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetRow(k, i);
                grid.Children.Add(k);
                var v = new TextBlock
                {
                    Text = items[i].Value ?? string.Empty,
                    FontSize = 11.5,
                    Foreground = Res("BrushText"),
                    Margin = new Thickness(0, 5, 0, 5),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 17
                };
                Grid.SetRow(v, i);
                Grid.SetColumn(v, 1);
                grid.Children.Add(v);
                int lines = Math.Max(1, (int)Math.Ceiling(((items[i].Value ?? string.Empty).Length) / 40.0));
                h += lines * 17.0 + 10;
            }
            AddBlock(grid, h + 6);
        }

        private void AddTable(string[] headers, double[] weights, IEnumerable<string[]> rows, double fontSize = 11.5)
        {
            var list = rows == null ? new List<string[]>() : rows.ToList();
            if (list.Count == 0)
            {
                AddParagraph("（无记录）");
                return;
            }
            double rowH = fontSize * 1.75;
            double headH = headers == null ? 0 : rowH + 2;
            int idx = 0;
            while (idx < list.Count)
            {
                double avail = PageCapacity - _curHeight - headH - 8;
                int canFit = (int)Math.Floor(avail / rowH);
                if (_curPageRoot.Children.Count > 0 && canFit < 3)
                {
                    NewPage();
                    continue;
                }
                if (canFit < 4) canFit = 4;
                int take = Math.Min(canFit, list.Count - idx);
                var part = list.GetRange(idx, take);
                var grid = BuildTableGrid(headers, weights, part, fontSize);
                AddBlock(grid, headH + take * rowH + 4);
                idx += take;
                if (idx < list.Count) NewPage();
            }
        }

        private Grid BuildTableGrid(string[] headers, double[] weights, List<string[]> rows, double fontSize)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 4) };
            foreach (var w in weights)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            }
            int r = 0;
            if (headers != null)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int c = 0; c < headers.Length && c < weights.Length; c++)
                {
                    var tb = new TextBlock
                    {
                        Text = headers[c],
                        FontSize = fontSize - 0.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Res("BrushText"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(4, 3, 4, 3)
                    };
                    var cell = CellBorder(tb, true);
                    Grid.SetRow(cell, 0);
                    Grid.SetColumn(cell, c);
                    grid.Children.Add(cell);
                }
                r = 1;
            }
            foreach (var row in rows)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int c = 0; c < weights.Length; c++)
                {
                    string text = row != null && c < row.Length ? (row[c] ?? string.Empty) : string.Empty;
                    var tb = new TextBlock
                    {
                        Text = text,
                        FontSize = fontSize,
                        Foreground = Res("BrushText"),
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = fontSize * 1.4,
                        Margin = new Thickness(4, 3, 4, 3)
                    };
                    var cell = CellBorder(tb, false);
                    Grid.SetRow(cell, r);
                    Grid.SetColumn(cell, c);
                    grid.Children.Add(cell);
                }
                r++;
            }
            return grid;
        }
    }
}
