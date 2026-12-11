using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using HalconVisionStudio.Shared.Diagnostics;
using Microsoft.Win32;

namespace HalconVisionStudio.Views.Logs
{
    /// <summary>
    /// 统一执行日志查看器：类别/级别/关键字实时筛选、错误高亮、详情面板、导出、打开日志目录。
    /// 数据源为 ExecutionLogService 内存环形缓冲（最近 2000 条），新日志经 EntryLogged 事件实时追加。
    /// </summary>
    public partial class ExecutionLogWindow
    {
        /// <summary>列表行模型（包装日志条目，补充耗时显示列）。</summary>
        public sealed class LogRow
        {
            public ExecutionLogEntry Entry { get; init; }
            public DateTime Timestamp => Entry.Timestamp;
            public ExecLogLevel Level => Entry.Level;
            public string LevelText => Entry.LevelText;
            public string CategoryText => Entry.CategoryText;
            public string Scope => Entry.Scope;
            public string Message => Entry.Message;
            public string DurationText => Entry.DurationMs.HasValue ? $"{Entry.DurationMs.Value:F0}ms" : "";
        }

        /// <summary>类别下拉索引 → 枚举（0 为全部）。</summary>
        private static readonly ExecLogCategory[] CategoryMap =
        {
            ExecLogCategory.Workflow, ExecLogCategory.Node, ExecLogCategory.AiTool,
            ExecLogCategory.AiChat, ExecLogCategory.Comm, ExecLogCategory.App
        };

        private readonly System.Collections.ObjectModel.ObservableCollection<LogRow> rows = new();

        public ExecutionLogWindow()
        {
            InitializeComponent();
            LogGrid.ItemsSource = rows;

            ExecutionLogService.EntryLogged += OnEntryLogged;
            Loaded += (_, __) => Rebuild();
        }

        protected override void OnClosed(EventArgs e)
        {
            ExecutionLogService.EntryLogged -= OnEntryLogged;
            base.OnClosed(e);
        }

        /// <summary>新日志到达（后台线程触发）：调度到 UI 线程，通过筛选则追加。</summary>
        private void OnEntryLogged(ExecutionLogEntry entry)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!PassesFilter(entry)) return;
                rows.Add(new LogRow { Entry = entry });
                while (rows.Count > 2000) rows.RemoveAt(0);
                if (AutoScrollCheck.IsChecked == true && rows.Count > 0)
                {
                    LogGrid.ScrollIntoView(rows[rows.Count - 1]);
                }
                UpdateStatus();
            });
        }

        /// <summary>从内存快照按当前筛选条件重建列表。</summary>
        private void Rebuild()
        {
            if (!IsLoaded) return;

            rows.Clear();
            foreach (var entry in ExecutionLogService.Snapshot().Where(PassesFilter))
            {
                rows.Add(new LogRow { Entry = entry });
            }
            if (AutoScrollCheck.IsChecked == true && rows.Count > 0)
            {
                LogGrid.ScrollIntoView(rows[rows.Count - 1]);
            }
            UpdateStatus();
        }

        private bool PassesFilter(ExecutionLogEntry entry)
        {
            var categoryIndex = CategoryBox?.SelectedIndex ?? 0;
            if (categoryIndex > 0 && entry.Category != CategoryMap[categoryIndex - 1]) return false;

            var levelIndex = LevelBox?.SelectedIndex ?? 0;
            if (levelIndex > 0 && entry.Level != (ExecLogLevel)(levelIndex - 1)) return false;

            var keyword = KeywordBox?.Text?.Trim();
            if (!string.IsNullOrEmpty(keyword) &&
                !(entry.Scope?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true ||
                  entry.Message?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true ||
                  entry.Detail?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true))
            {
                return false;
            }
            return true;
        }

        private void UpdateStatus()
        {
            var errorCount = rows.Count(r => r.Level == ExecLogLevel.Error);
            StatusText.Text = $"显示 {rows.Count} 条（错误 {errorCount}）· 内存缓冲最近 2000 条";
        }

        private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => Rebuild();

        private void OnKeywordChanged(object sender, TextChangedEventArgs e) => Rebuild();

        private void OnLogSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LogGrid.SelectedItem is LogRow row)
            {
                var sb = new StringBuilder();
                sb.AppendLine(row.Entry.OneLine);
                if (!string.IsNullOrEmpty(row.Entry.Detail))
                {
                    sb.AppendLine();
                    sb.AppendLine(row.Entry.Detail);
                }
                DetailBox.Text = sb.ToString();
            }
            else
            {
                DetailBox.Text = "";
            }
        }

        private void OnExport(object sender, RoutedEventArgs e)
        {
            if (rows.Count == 0)
            {
                StatusText.Text = "当前没有可导出的日志";
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "导出执行日志",
                Filter = "文本文件 (*.txt)|*.txt|日志文件 (*.log)|*.log",
                FileName = $"exec_export_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
            };
            if (dialog.ShowDialog(this) != true) return;

            var sb = new StringBuilder();
            foreach (var row in rows)
            {
                sb.AppendLine(row.Entry.OneLine);
                if (!string.IsNullOrEmpty(row.Entry.Detail))
                {
                    foreach (var line in row.Entry.Detail.Split('\n'))
                        sb.Append("    ").AppendLine(line.TrimEnd('\r'));
                }
            }
            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(false));
            StatusText.Text = $"✓ 已导出 {rows.Count} 条到 {Path.GetFileName(dialog.FileName)}";
        }

        private void OnOpenLogDir(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(ExecutionLogService.LogDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = ExecutionLogService.LogDirectory,
                UseShellExecute = true
            });
        }
    }
}