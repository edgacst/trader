using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StockCasterLive;

/// <summary>
/// 오버레이를 최종 방송 화면의 어디에, 얼마나 크게 보여줄지 고르는 대화상자.
/// 처음에는 "왼쪽 위/오른쪽 위/..." 중에서 고르는 방식이었는데, 사용자가 마우스로
/// 직접 끌어서 원하는 위치에 놓고 싶다고 해서, 지금 방송 중인(또는 방송할) 메인 화면의
/// 실제 스냅샷 위에 파란 상자를 올려두고 그걸 드래그로 옮기는 방식으로 바꿨다.
/// 크기는 여전히 드롭다운(작게/보통/크게)으로 고른다 — 크기까지 드래그로 조절하게 하면
/// 구현이 훨씬 복잡해지는데, 지금은 "원하는 위치에 놓을 수 있는가"가 핵심이라 크기는
/// 단순하게 유지했다.
/// </summary>
public partial class OverlayPlacementWindow : Window
{
    private readonly double _aspectRatio;
    private readonly double _canvasWidth;
    private readonly double _canvasHeight;
    private Point? _dragStart;
    private Point _boxStartPosition;

    public double PlacementX { get; private set; }
    public double PlacementY { get; private set; }
    public double PlacementWidth { get; private set; }
    public double PlacementHeight { get; private set; }

    public OverlayPlacementWindow(CaptureRegion? mainRegion, double sourceAspectRatio)
    {
        InitializeComponent();
        _aspectRatio = sourceAspectRatio > 0 ? sourceAspectRatio : 1.0;

        BitmapSource? snapshot = null;
        try
        {
            if (mainRegion is not null)
                snapshot = WindowCaptureService.CaptureScreenRegion(mainRegion, 520, 380);
        }
        catch
        {
            // 미리보기 캡처에 실패해도 위치 지정 자체는 계속할 수 있어야 한다 — 아래에서
            // 빈 배경으로 대체한다.
        }

        if (snapshot is not null)
        {
            PreviewImage.Source = snapshot;
            _canvasWidth = snapshot.PixelWidth;
            _canvasHeight = snapshot.PixelHeight;
        }
        else
        {
            double ratio = mainRegion is { Width: > 0, Height: > 0 }
                ? mainRegion.Width / (double)mainRegion.Height
                : 16.0 / 9.0;
            _canvasWidth = 480;
            _canvasHeight = Math.Max(160, 480 / ratio);
            PreviewHost.Background = new SolidColorBrush(Color.FromRgb(0x22, 0x28, 0x33));
        }

        PreviewHost.Width = _canvasWidth;
        PreviewHost.Height = _canvasHeight;
        PlacementCanvas.Width = _canvasWidth;
        PlacementCanvas.Height = _canvasHeight;

        SizeCombo.SelectedIndex = 1; // 보통 크기를 기본값으로.
        ApplyBoxSize(0.24);

        // 기본 위치는 오른쪽 위 — 여기서 드래그로 원하는 곳으로 옮기면 된다.
        Canvas.SetLeft(OverlayBox, _canvasWidth - OverlayBox.Width - 6);
        Canvas.SetTop(OverlayBox, 6);

        Loaded += OverlayPlacementWindow_Loaded;
    }

    private void OverlayPlacementWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // 모니터가 여러 개이고 배율(DPI)이 서로 다르면, WindowStartupLocation="CenterOwner"가
        // 계산을 잘못해서 창(특히 아래쪽 확인/취소 버튼)이 화면 밖으로 밀려날 수 있다.
        // 창이 다 그려진 뒤, 가상 화면(모든 모니터를 합친 범위) 안에 반드시 들어오도록
        // 위치를 한 번 더 보정한다.
        double minLeft = SystemParameters.VirtualScreenLeft;
        double maxLeft = minLeft + SystemParameters.VirtualScreenWidth - ActualWidth;
        double minTop = SystemParameters.VirtualScreenTop;
        double maxTop = minTop + SystemParameters.VirtualScreenHeight - ActualHeight;

        if (maxLeft >= minLeft)
            Left = Math.Clamp(Left, minLeft, maxLeft);
        if (maxTop >= minTop)
            Top = Math.Clamp(Top, minTop, maxTop);
    }

    private void ApplyBoxSize(double widthFraction)
    {
        double boxWidth = Math.Min(_canvasWidth, _canvasWidth * widthFraction);
        double boxHeight = Math.Clamp(boxWidth / _aspectRatio, 8, _canvasHeight);
        OverlayBox.Width = boxWidth;
        OverlayBox.Height = boxHeight;
        ClampBoxPosition();
    }

    private void ClampBoxPosition()
    {
        double left = Canvas.GetLeft(OverlayBox);
        double top = Canvas.GetTop(OverlayBox);
        if (double.IsNaN(left)) left = 0;
        if (double.IsNaN(top)) top = 0;

        left = Math.Clamp(left, 0, Math.Max(0, _canvasWidth - OverlayBox.Width));
        top = Math.Clamp(top, 0, Math.Max(0, _canvasHeight - OverlayBox.Height));
        Canvas.SetLeft(OverlayBox, left);
        Canvas.SetTop(OverlayBox, top);
    }

    private void SizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 생성자가 끝나기 전(InitializeComponent 중)에도 ComboBox 기본 선택으로 인해
        // 이 핸들러가 불릴 수 있으므로, 아직 준비 안 된 경우는 조용히 건너뛴다.
        if (OverlayBox is null || _canvasWidth <= 0)
            return;

        double widthFraction = SizeCombo.SelectedIndex switch
        {
            0 => 0.16,
            2 => 0.32,
            _ => 0.24
        };
        ApplyBoxSize(widthFraction);
    }

    private void OverlayBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(PlacementCanvas);
        _boxStartPosition = new Point(Canvas.GetLeft(OverlayBox), Canvas.GetTop(OverlayBox));
        OverlayBox.CaptureMouse();
        e.Handled = true;
    }

    private void OverlayBox_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point current = e.GetPosition(PlacementCanvas);
        double deltaX = current.X - _dragStart.Value.X;
        double deltaY = current.Y - _dragStart.Value.Y;
        Canvas.SetLeft(OverlayBox, _boxStartPosition.X + deltaX);
        Canvas.SetTop(OverlayBox, _boxStartPosition.Y + deltaY);
        ClampBoxPosition();
    }

    private void OverlayBox_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        OverlayBox.ReleaseMouseCapture();
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        double left = Canvas.GetLeft(OverlayBox);
        double top = Canvas.GetTop(OverlayBox);
        if (double.IsNaN(left)) left = 0;
        if (double.IsNaN(top)) top = 0;

        PlacementX = Math.Clamp(left / _canvasWidth, 0, 1);
        PlacementY = Math.Clamp(top / _canvasHeight, 0, 1);
        PlacementWidth = Math.Clamp(OverlayBox.Width / _canvasWidth, 0.01, 1);
        PlacementHeight = Math.Clamp(OverlayBox.Height / _canvasHeight, 0.01, 1);
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            CancelButton_Click(sender, e);
    }
}
