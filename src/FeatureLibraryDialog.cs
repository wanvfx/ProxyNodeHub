using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ProxyNodeHub;

public class FeatureLibraryDialog : Form
{
    private TextBox _txtImport = null!;
    private Label _lblRuleCount = null!;
    private TableLayoutPanel _rulesList = null!;

    public FeatureLibraryDialog()
    {
        Text = "特征库管理";
        Size = new Size(640, 600);
        MinimumSize = new Size(540, 600);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = Theme.Paper;
        ForeColor = Theme.Ink;
        Font = Fonts.Ui9;
        AutoScaleMode = AutoScaleMode.Dpi;

        BuildUi();
        LoadRules();

        Load += (s, e) => { Win32Interop.EnableDarkTitle(this, false); Win32Interop.EnableRoundedCorners(this); };
        KeyPreview = true;
        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    private void BuildUi()
    {
        var scrollHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Theme.Paper,
            Margin = new Padding(0)
        };
        var main = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(24, 20, 24, 20),
            RowCount = 3,
            ColumnCount = 1,
            BackColor = Theme.Paper,
            Margin = new Padding(0)
        };
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, 300f));
        main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        scrollHost.Controls.Add(main);
        Controls.Add(scrollHost);

        var defaultCard = CreateCard(Theme.InkMid, autoSize: true);
        var defaultLayout = CreateCardLayout(defaultCard, 2);
        defaultLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        defaultLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        defaultLayout.Controls.Add(CreateTitleBar("默认特征库", "内置 · 不可修改", Theme.InkMid), 0, 0);
        defaultLayout.Controls.Add(new Label
        {
            Text = "L1 特征库学习  L2 已知映射  L3 文件树探测\nL4 常见路径    L5 README 解析  L6 兜底候选",
            ForeColor = Theme.InkMid,
            Font = Fonts.Mono85,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 0),
            BackColor = Theme.PaperHi
        }, 0, 1);
        main.Controls.Add(defaultCard, 0, 0);

        var customCard = CreateCard(Theme.Stamp, autoSize: false);
        var customLayout = CreateCardLayout(customCard, 3);
        customLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        customLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        customLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _lblRuleCount = new Label
        {
            Text = "0 条规则",
            ForeColor = Theme.Stamp,
            Font = Fonts.Mono85,
            AutoSize = true,
            Margin = new Padding(12, 8, 0, 0),
            BackColor = Theme.PaperHi
        };
        customLayout.Controls.Add(CreateTitleBar("自定义特征库", "", Theme.Stamp, _lblRuleCount), 0, 0);

        _rulesList = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 1,
            BackColor = Theme.PaperHi,
            Margin = new Padding(0, 4, 0, 4),
            Padding = new Padding(0)
        };
        customLayout.Controls.Add(_rulesList, 0, 1);

        var importPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.PaperHi,
            Margin = new Padding(0, 4, 0, 0),
            Padding = new Padding(0)
        };
        importPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        importPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        importPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        importPanel.Controls.Add(new Label
        {
            Text = "导入特征码 (粘贴 JSON):",
            ForeColor = Theme.Ink,
            Font = Fonts.Ui9Bold,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 4),
            BackColor = Theme.PaperHi
        }, 0, 0);
        _txtImport = new TextBox
        {
            Multiline = true,
            Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Theme.PaperDeep,
            ForeColor = Theme.Ink,
            Font = Fonts.Mono85,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0)
        };
        importPanel.Controls.Add(_txtImport, 0, 1);

        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.PaperHi,
            Margin = new Padding(0, 8, 0, 0),
            Padding = new Padding(0)
        };
        var btnImport = new ModernButton { Text = "📥 导入", BaseColor = Theme.Stamp, ForeColor = Theme.Paper, Size = new Size(80, 32) };
        btnImport.Click += (s, e) => ImportFeatureCode();
        var btnExport = new ModernButton { Text = "📤 导出", Ghost = true, BackColor = Theme.PaperHi, Size = new Size(80, 32) };
        btnExport.Click += (s, e) => ExportFeatureCode();
        var btnReset = new ModernButton { Text = "🔄 重置", Ghost = true, BackColor = Theme.PaperHi, Size = new Size(80, 32) };
        btnReset.Click += (s, e) => ResetCustom();
        btnPanel.Controls.AddRange(new Control[] { btnImport, btnExport, btnReset });
        importPanel.Controls.Add(btnPanel, 0, 2);
        customLayout.Controls.Add(importPanel, 0, 2);
        main.Controls.Add(customCard, 0, 1);

        var docCard = CreateCard(Theme.Stamp, autoSize: true);
        var docLayout = CreateCardLayout(docCard, 3);
        docLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        docLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        docLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        docLayout.Controls.Add(CreateTitleBar("特征库文档", "复制给 AI", Theme.Stamp), 0, 0);
        docLayout.Controls.Add(new Label
        {
            Text = "复制给 AI 生成特征码，粘贴到导入框即可",
            ForeColor = Theme.InkMid,
            Font = Fonts.Ui9,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 0),
            BackColor = Theme.PaperHi
        }, 0, 1);
        var btnCopyDoc = new ModernButton
        {
            Text = "📋 复制文档", BaseColor = Theme.Stamp, ForeColor = Theme.Paper,
            Size = new Size(130, 32), Margin = new Padding(0, 8, 0, 0)
        };
        btnCopyDoc.Click += (s, e) =>
        {
            try
            {
                Clipboard.SetText(CustomFeatureLibrary.GetDocument());
                btnCopyDoc.Text = "✓ 已复制";
                var t = new System.Windows.Forms.Timer { Interval = 1500 };
                t.Tick += (s2, e2) => { btnCopyDoc.Text = "📋 复制文档"; t.Stop(); t.Dispose(); };
                t.Start();
            }
            catch { }
        };
        docLayout.Controls.Add(btnCopyDoc, 0, 2);
        main.Controls.Add(docCard, 0, 2);
    }

    private Panel CreateCard(Color accentColor, bool autoSize)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.PaperHi,
            Margin = new Padding(0, 0, 0, 12),
            Padding = new Padding(0),
            AutoSize = autoSize,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        card.Paint += (s, e) =>
        {
            using var border = new Pen(Theme.Hairline, 1f);
            e.Graphics.DrawRectangle(border, 0, 0, card.Width - 1, card.Height - 1);
            using var accent = new SolidBrush(accentColor);
            e.Graphics.FillRectangle(accent, 0, 0, 4, card.Height);
        };
        return card;
    }

    private static TableLayoutPanel CreateCardLayout(Panel card, int rows)
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = rows,
            BackColor = Theme.PaperHi,
            Margin = new Padding(0),
            Padding = new Padding(16, 8, 16, 12)
        };
        card.Controls.Add(layout);
        return layout;
    }

    private static Panel CreateTitleBar(string title, string badge, Color badgeColor, Label? trailing = null)
    {
        var bar = new Panel { Dock = DockStyle.Fill, Height = 32, BackColor = Theme.PaperHi, Margin = new Padding(0) };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        flow.Controls.Add(new Label
        {
            Text = title,
            Font = Fonts.Ui11Bold,
            ForeColor = Theme.Ink,
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 0),
            BackColor = Theme.PaperHi
        });
        if (!string.IsNullOrEmpty(badge))
        {
            flow.Controls.Add(new Label
            {
                Text = badge,
                Font = Fonts.Mono85,
                ForeColor = badgeColor,
                AutoSize = true,
                Margin = new Padding(12, 8, 0, 0),
                BackColor = Theme.PaperHi
            });
        }
        if (trailing != null) flow.Controls.Add(trailing);
        bar.Controls.Add(flow);
        return bar;
    }

    private void LoadRules()
    {
        var pack = CustomFeatureLibrary.Pack;
        _lblRuleCount.Text = $"{pack.Rules.Count} 条规则";
        _rulesList.SuspendLayout();
        _rulesList.Controls.Clear();
        _rulesList.RowStyles.Clear();
        _rulesList.RowCount = 1;

        if (pack.Rules.Count == 0)
        {
            _rulesList.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _rulesList.Controls.Add(new Label
            {
                Text = "暂无自定义规则",
                ForeColor = Theme.InkMid,
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(4, 4, 4, 4),
                Font = Fonts.Ui9,
                BackColor = Theme.PaperHi
            }, 0, 0);
        }
        else
        {
            var row = 0;
            foreach (var rule in pack.Rules.Take(3))
            {
                _rulesList.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var item = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    Height = 28,
                    ColumnCount = 2,
                    RowCount = 1,
                    Margin = new Padding(0, 2, 0, 2),
                    Padding = new Padding(0),
                    BackColor = Theme.PaperDeep
                };
                item.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
                item.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28f));
                item.Paint += (s, e) =>
                {
                    using var pen = new Pen(Theme.Hairline, 1f);
                    e.Graphics.DrawRectangle(pen, 0, 0, item.Width - 1, item.Height - 1);
                };
                var lbl = new Label
                {
                    Text = $"● {rule.Description}",
                    ForeColor = Theme.Ink,
                    AutoSize = true,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(6, 4, 0, 0),
                    Font = Fonts.Ui9,
                    BackColor = Theme.PaperDeep
                };
                var btnDel = new ModernButton
                {
                    Text = "✕", Ghost = true, BackColor = Theme.PaperDeep,
                    Size = new Size(24, 20), Dock = DockStyle.Fill, Margin = new Padding(0)
                };
                var ruleId = rule.Id;
                btnDel.Click += (s, e) => DeleteRule(ruleId);
                item.Controls.Add(lbl, 0, 0);
                item.Controls.Add(btnDel, 1, 0);
                _rulesList.Controls.Add(item, 0, row++);
            }
            if (pack.Rules.Count > 3)
            {
                _rulesList.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _rulesList.Controls.Add(new Label
                {
                    Text = $"... 还有 {pack.Rules.Count - 3} 条",
                    ForeColor = Theme.InkMid,
                    AutoSize = true,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(4, 2, 0, 0),
                    Font = Fonts.Mono85,
                    BackColor = Theme.PaperHi
                }, 0, row++);
            }
            _rulesList.RowCount = row;
        }

        _rulesList.ResumeLayout(true);
    }

    private void ImportFeatureCode()
    {
        var json = _txtImport.Text.Trim();
        if (string.IsNullOrEmpty(json))
        {
            MessageBox.Show("请先粘贴特征码 JSON", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var (ok, error, pack) = CustomFeatureLibrary.Import(json);
        if (!ok || pack == null)
        {
            MessageBox.Show($"导入失败:\n{error}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var existing = CustomFeatureLibrary.Pack;
        var existingIds = existing.Rules.Select(r => r.Id).ToHashSet();
        int added = 0;
        foreach (var rule in pack.Rules)
        {
            if (existingIds.Contains(rule.Id)) continue;
            existing.Rules.Add(rule);
            added++;
        }
        CustomFeatureLibrary.Save(existing);
        LoadRules();
        _txtImport.Clear();
        MessageBox.Show($"成功导入 {added} 条规则", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ExportFeatureCode()
    {
        var pack = CustomFeatureLibrary.Pack;
        if (pack.Rules.Count == 0)
        {
            MessageBox.Show("没有可导出的规则", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(pack, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            Clipboard.SetText(json);
            MessageBox.Show("特征码已复制到剪贴板", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch { }
    }

    private void ResetCustom()
    {
        if (MessageBox.Show("确定要清空所有自定义规则?", "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        CustomFeatureLibrary.Reset();
        LoadRules();
    }

    private void DeleteRule(string ruleId)
    {
        var pack = CustomFeatureLibrary.Pack;
        pack.Rules.RemoveAll(r => r.Id == ruleId);
        CustomFeatureLibrary.Save(pack);
        LoadRules();
    }
}
