using System.Windows;
using System.Windows.Input;
using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.App.Views;

/// <summary>패시브 트리만 크게 보는 창. 빌드 찾기에서 구간이나 캐릭터를 바꾸면 여기도 따라 바뀐다.</summary>
public partial class PassiveMapWindow : Window
{
    private (Build Build, BuildStage Stage)? shown;

    public PassiveMapWindow()
    {
        InitializeComponent();
        Width = Math.Clamp(SystemParameters.WorkArea.Width * 0.85, MinWidth, 1500);
        Height = Math.Clamp(SystemParameters.WorkArea.Height * 0.88, MinHeight, 1100);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
    }

    /// <summary>구간이 그대로면 보던 자리와 확대를 지키려고 다시 그리지 않는다.</summary>
    public void Show(Build build, BuildStage stage, string levels, TakenPassives taken)
    {
        if (shown == (build, stage))
        {
            return;
        }

        shown = (build, stage);
        TitleText.Text = $"{build.Name} · {stage.Name} ({levels}) 패시브";
        Map.Show(build.ClassName, taken, stage.Passives);
        Legend.Show(taken, stage.Passives);
    }

    private void OnFocusClick(object sender, RoutedEventArgs e) => Map.ShowFocus();

    private void OnWholeClick(object sender, RoutedEventArgs e) => Map.ShowWhole();

    private void OnZoomInClick(object sender, RoutedEventArgs e) => Map.Zoom(1.4);

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => Map.Zoom(1 / 1.4);

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
