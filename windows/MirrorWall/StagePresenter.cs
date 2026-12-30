using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MirrorWall.Core;

namespace MirrorWall;

internal sealed partial class StageControls
{
    public ScrollViewer? SceneList { get; private set; }

    private static readonly Brush ReadyGreen = Themes.Frozen(Color.FromRgb(52, 199, 89));
    private static readonly Brush HighlightedGreen = Themes.Frozen(Color.FromRgb(33, 125, 64));
    private static readonly Brush HighlightedOrange = Themes.Frozen(Color.FromRgb(166, 74, 8));

    private UIElement PresenterScenes(IReadOnlyList<StageReadiness> readiness, double scrollOffset)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var cards = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        cards.Children.Add(SceneCard(Model.IsOnStandby ? "STANDBY" : "NOW", Model.CurrentScene,
            Model.IsOnStandby ? Brushes.Orange : ReadyGreen));
        var next = Model.NextScene;
        var nextButton = new Button
        {
            Content = SceneCard("NEXT", next),
            Template = SolidHudTemplate,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            IsEnabled = next != null,
        };
        nextButton.Click += (_, _) =>
        {
            if (next != null) menus.ApplyScene(next.Id);
        };
        Grid.SetColumn(nextButton, 2);
        cards.Children.Add(nextButton);
        stack.Children.Add(cards);
        stack.Children.Add(SectionTitle("Scenes"));

        SceneList = null;
        if (Model.Scenes.Count > 0)
        {
            var rows = new StackPanel();
            for (int index = 0; index < Model.Scenes.Count; index++)
                rows.Children.Add(SceneButton(Model.Scenes[index], readiness[index]));
            ((Button)rows.Children[^1]).Margin = new Thickness(0);
            SceneList = new ScrollViewer
            {
                Content = rows,
                MaxHeight = 252,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            SceneList.ScrollToVerticalOffset(scrollOffset);
            stack.Children.Add(SceneList);
        }
        var menu = ScenesMenu(null);
        menu.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        menu.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 6, 0, 0));
        stack.Children.Add(menu);
        return stack;
    }

    private static Border SceneCard(string title, SavedStageLayout? scene, Brush? outline = null)
    {
        var labels = new StackPanel();
        labels.Children.Add(new TextBlock
        {
            Text = title, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = outline ?? White(140),
            Margin = new Thickness(0, 0, 0, 4),
        });
        labels.Children.Add(new TextBlock
        {
            Text = scene?.Name ?? "None", FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = scene == null ? White(140) : Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return new Border
        {
            Child = labels, Padding = new Thickness(9), CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1), BorderBrush = outline ?? Brushes.Transparent, Background = White(20),
        };
    }

    private FrameworkElement SceneStatus(StageReadiness readiness, bool current)
    {
        if (readiness.Kind == StageReadinessKind.Empty)
            return new TextBlock { Text = "Empty", Foreground = Brushes.Gray, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        if (readiness.Kind == StageReadinessKind.Ready)
        {
            var dot = new Ellipse { Width = 7, Height = 7, Fill = current ? HighlightedGreen : ReadyGreen, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(dot, "Ready");
            return dot;
        }

        var status = new DockPanel
        {
            MaxWidth = 130, Margin = new Thickness(8, 0, 0, 0), Background = Brushes.Transparent,
            ToolTip = Tip(string.Join("\n", readiness.Issues.Select(issue => $"{issue.Name}: {issue.Reason}"))),
        };
        var warning = new TextBlock
        {
            FontFamily = (FontFamily)Application.Current.Resources["Icons"], Text = Glyphs.Warning, FontSize = 12,
            Foreground = current ? HighlightedOrange : Brushes.Orange, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        status.Children.Add(warning);
        status.Children.Add(new TextBlock
        {
            Text = string.Join(", ", readiness.Issues.Select(issue => issue.Name)), TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
        });
        TipTiming(status);
        return status;
    }
}
