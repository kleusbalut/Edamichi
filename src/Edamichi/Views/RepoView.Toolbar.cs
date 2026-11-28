using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using RingPath = System.Windows.Shapes.Path;
using System.Windows.Threading;

namespace Edamichi.Views;

/// <summary>ツールバーのボタンに出す操作の状態。</summary>
public enum ToolPhase { Idle, Busy, Done, Fail }

/// <summary>
/// ツールバーのボタン (フェッチ・プル・プッシュなど) に操作の状態を出す。
/// 実行中はアイコンが回転する輪に変わり、ボタンが強調される。終わると ✓ (数秒で元に戻る)、失敗すると ✗ (エラーを閉じるまで)。
/// 左下のステータスバーだけでは気づきにくいため。
/// </summary>
public partial class RepoView
{
    private sealed class ToolIndicator
    {
        public required Button Button { get; init; }
        public required FrameworkElement Icon { get; init; }
        public required RingPath Ring { get; init; }
        public required TextBlock Mark { get; init; }
        public required TextBlock? Label { get; init; }
        public object? Tip { get; set; }
        public ToolPhase Phase { get; set; }
        public bool AutoReset { get; set; }
        public DispatcherTimer? Timer { get; set; }
    }

    private readonly Dictionary<string, ToolIndicator> _tools = new();

    private void InitToolIndicators()
    {
        foreach (var (key, b) in new[]
                 {
                     ("fetch", FetchButton), ("pull", PullButton), ("push", PushButton), ("stash", StashButton),
                     ("stashpop", StashPopButton), ("merge", MergeButton), ("refresh", RefreshButton),
                 })
        {
            var panel = b.Content as StackPanel ?? (b.Content as Grid)?.Children.OfType<StackPanel>().FirstOrDefault();
            if (panel == null || panel.Children.Count == 0 || panel.Children[0] is not FrameworkElement icon) continue;
            var label = panel.Children.OfType<TextBlock>().LastOrDefault(t => t != icon);
            panel.Children.RemoveAt(0);
            // アイコンと同じ場所に、実行中の輪と結果の印を重ねる
            var ring = new RingPath
            {
                Data = Geometry.Parse("M 8,1.5 A 6.5,6.5 0 1 1 1.5,8"),
                Stroke = (Brush)FindResource("Accent"),
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 16, Height = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(),
                Visibility = Visibility.Collapsed,
            };
            var mark = new TextBlock
            {
                Style = (Style)FindResource("TbIcon"),
                FontWeight = FontWeights.Bold,
                Visibility = Visibility.Collapsed,
            };
            var host = new Grid { HorizontalAlignment = HorizontalAlignment.Center, MinHeight = 18 };
            host.Children.Add(icon);
            host.Children.Add(ring);
            host.Children.Add(mark);
            panel.Children.Insert(0, host);
            _tools[key] = new ToolIndicator { Button = b, Icon = icon, Ring = ring, Mark = mark, Label = label, Tip = b.ToolTip };
        }
    }

    /// <summary>操作名 (RunOp のラベル) → ツールバーのボタン。</summary>
    private static string? ToolFor(string label)
    {
        // 操作名は表示言語に合わせて L() で作られているので、同じく L() で比べる
        foreach (var (ja, key) in s_toolLabels)
            if (label == L(ja)) return key;
        return null;
    }

    private static readonly (string Ja, string Key)[] s_toolLabels =
    {
        ("フェッチ", "fetch"), ("プル", "pull"), ("プッシュ", "push"), ("タグをプッシュ", "push"), ("スタッシュ", "stash"),
        ("スタッシュをポップ", "stashpop"), ("スタッシュを適用", "stashpop"), ("マージ", "merge"), ("リベース", "merge"),
    };

    /// <param name="text">ボタンのツールチップに出す説明 (実行中・結果)。</param>
    /// <param name="autoReset">失敗の表示も数秒で消す (自動フェッチなど、ユーザーが始めていない操作)。</param>
    private void SetTool(string? key, ToolPhase phase, string? text = null, bool autoReset = false)
    {
        if (key == null || !_tools.TryGetValue(key, out var t)) return;
        t.Timer?.Stop();
        t.Phase = phase;
        t.AutoReset = autoReset;
        var rot = (RotateTransform)t.Ring.RenderTransform;
        rot.BeginAnimation(RotateTransform.AngleProperty, null);

        t.Icon.Visibility = phase == ToolPhase.Idle ? Visibility.Visible : Visibility.Hidden;
        t.Ring.Visibility = phase == ToolPhase.Busy ? Visibility.Visible : Visibility.Collapsed;
        t.Mark.Visibility = phase is ToolPhase.Done or ToolPhase.Fail ? Visibility.Visible : Visibility.Collapsed;
        t.Mark.Text = phase == ToolPhase.Fail ? "" : "";   // ✗ / ✓
        t.Mark.Foreground = (Brush)FindResource(phase == ToolPhase.Fail ? "St.Deleted" : "St.Added");
        if (phase == ToolPhase.Busy)
            rot.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });

        if (phase == ToolPhase.Busy) t.Button.Background = (Brush)FindResource("Select");
        else t.Button.ClearValue(BackgroundProperty);
        if (t.Label != null)
        {
            if (phase == ToolPhase.Busy) t.Label.Foreground = (Brush)FindResource("Accent");
            else if (phase == ToolPhase.Fail) t.Label.Foreground = (Brush)FindResource("St.Deleted");
            else t.Label.ClearValue(TextBlock.ForegroundProperty);
            t.Label.FontWeight = phase == ToolPhase.Busy ? FontWeights.SemiBold : FontWeights.Normal;
        }
        t.Button.ToolTip = phase == ToolPhase.Idle || text == null ? t.Tip : text;

        // ✓ は数秒で、自動の操作の ✗ は少し長めに表示して元に戻す (手で始めた操作の ✗ はエラーを閉じるまで残す)
        if (phase == ToolPhase.Done || (phase == ToolPhase.Fail && autoReset))
        {
            t.Timer ??= new DispatcherTimer();
            t.Timer.Interval = TimeSpan.FromSeconds(phase == ToolPhase.Done ? 3 : 15);
            t.Timer.Tick -= OnToolTimer;
            t.Timer.Tag = key;
            t.Timer.Tick += OnToolTimer;
            t.Timer.Start();
        }
    }

    private void OnToolTimer(object? sender, EventArgs e)
    {
        if (sender is DispatcherTimer { Tag: string key } timer)
        {
            timer.Stop();
            SetTool(key, ToolPhase.Idle);
        }
    }

    // ---- テスト用: ボタンの状態を撮る
    public void SetToolForTest(string key, ToolPhase phase)
    {
        SetTool(key, phase, "test");
        if (_tools.TryGetValue(key, out var t)) t.Timer?.Stop();   // 撮影まで ✓ を残す
    }
}
