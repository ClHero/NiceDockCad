using Microsoft.Win32;
using NiceDockCad.Core.Helpers;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace NiceDockCad.Dialogs
{
    /// <summary>
    /// 图片裁剪对话框：显示原图 + 可拖拽/缩放的方形选择框，裁剪结果缩放至 100x100。
    /// </summary>
    public partial class CropImageDialog : Window
    {
        /// <summary>裁剪结果（100x100 BitmapSource），取消时为 null</summary>
        public BitmapSource? Result { get; private set; }

        /// <summary>当前正在使用的原始图片（重新选择后也会更新）</summary>
        public BitmapSource SourceBitmap => _sourceImage;

        private BitmapSource _sourceImage;
        private readonly double _containerSize = 420;

        // 图片在容器中的实际渲染位置和尺寸
        private double _imgOffsetX, _imgOffsetY, _imgRenderedW, _imgRenderedH, _renderScale;

        // 选择框（显示坐标）
        private double _selX, _selY, _selSize;

        // 拖拽状态
        private enum DragMode { None, Move, Resize }
        private DragMode _dragMode = DragMode.None;
        private Point _dragStart;
        private double _dragOrigX, _dragOrigY, _dragOrigSize;

        // 遮罩元素
        private readonly Rectangle _maskTop = CreateMaskRect();
        private readonly Rectangle _maskBottom = CreateMaskRect();
        private readonly Rectangle _maskLeft = CreateMaskRect();
        private readonly Rectangle _maskRight = CreateMaskRect();
        private readonly Rectangle _selBorder = new()
        {
            Stroke = Brushes.White,
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 2 }
        };
        private readonly Rectangle _resizeHandle = new()
        {
            Width = 12,
            Height = 12,
            Fill = Brushes.White,
            Stroke = Brushes.Black,
            StrokeThickness = 0.5,
            Cursor = Cursors.SizeNWSE
        };

        private static Rectangle CreateMaskRect() => new()
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
            IsHitTestVisible = false
        };

        /// <param name="sourceImage">原始未裁剪图片</param>
        public CropImageDialog(BitmapSource sourceImage)
        {
            InitializeComponent();
            _sourceImage = sourceImage;
            SourceImage.Source = sourceImage;
            SourceImage.Loaded += OnImageLoaded;
        }

        private void OnImageLoaded(object sender, RoutedEventArgs e)
        {
            CalculateImageLayout();
            InitSelection();
            BuildOverlay();
            OverlayCanvas.MouseLeftButtonDown += OverlayCanvas_MouseLeftButtonDown;
            OverlayCanvas.MouseMove += OverlayCanvas_MouseMove;
            OverlayCanvas.MouseLeftButtonUp += OverlayCanvas_MouseLeftButtonUp;
        }

        /// <summary>
        /// 计算图片在容器中的渲染位置和缩放比
        /// </summary>
        private void CalculateImageLayout()
        {
            double imgW = _sourceImage.PixelWidth;
            double imgH = _sourceImage.PixelHeight;
            if (imgW == 0 || imgH == 0) return;

            _renderScale = Math.Min(_containerSize / imgW, _containerSize / imgH);
            _imgRenderedW = imgW * _renderScale;
            _imgRenderedH = imgH * _renderScale;
            _imgOffsetX = (_containerSize - _imgRenderedW) / 2;
            _imgOffsetY = (_containerSize - _imgRenderedH) / 2;
        }

        /// <summary>
        /// 初始化选择框：居中，大小为图片短边的 70%
        /// </summary>
        private void InitSelection()
        {
            _selSize = Math.Min(_imgRenderedW, _imgRenderedH) * 0.7;
            _selX = _imgOffsetX + (_imgRenderedW - _selSize) / 2;
            _selY = _imgOffsetY + (_imgRenderedH - _selSize) / 2;
            ClampSelection();
        }

        /// <summary>
        /// 构建遮罩层（四块暗色矩形 + 选择框边框 + 缩放手柄）
        /// </summary>
        private void BuildOverlay()
        {
            OverlayCanvas.Children.Clear();
            OverlayCanvas.Children.Add(_maskTop);
            OverlayCanvas.Children.Add(_maskBottom);
            OverlayCanvas.Children.Add(_maskLeft);
            OverlayCanvas.Children.Add(_maskRight);
            OverlayCanvas.Children.Add(_selBorder);
            OverlayCanvas.Children.Add(_resizeHandle);
            UpdateOverlay();
        }

        private void UpdateOverlay()
        {
            double cw = _containerSize;
            double ch = _containerSize;

            // 四块遮罩
            Canvas.SetLeft(_maskTop, 0);          Canvas.SetTop(_maskTop, 0);
            _maskTop.Width = cw;                   _maskTop.Height = Math.Max(0, _selY);

            Canvas.SetLeft(_maskBottom, 0);        Canvas.SetTop(_maskBottom, _selY + _selSize);
            _maskBottom.Width = cw;                _maskBottom.Height = Math.Max(0, ch - _selY - _selSize);

            Canvas.SetLeft(_maskLeft, 0);          Canvas.SetTop(_maskLeft, _selY);
            _maskLeft.Width = Math.Max(0, _selX);  _maskLeft.Height = _selSize;

            Canvas.SetLeft(_maskRight, _selX + _selSize); Canvas.SetTop(_maskRight, _selY);
            _maskRight.Width = Math.Max(0, cw - _selX - _selSize); _maskRight.Height = _selSize;

            // 选择框
            Canvas.SetLeft(_selBorder, _selX);     Canvas.SetTop(_selBorder, _selY);
            _selBorder.Width = _selSize;            _selBorder.Height = _selSize;

            // 缩放手柄（右下角）
            Canvas.SetLeft(_resizeHandle, _selX + _selSize - 6);
            Canvas.SetTop(_resizeHandle, _selY + _selSize - 6);
        }

        /// <summary>
        /// 将选择框约束在图片范围内
        /// </summary>
        private void ClampSelection()
        {
            double maxSel = Math.Min(_imgRenderedW, _imgRenderedH);
            if (_selSize > maxSel) _selSize = maxSel;
            if (_selSize < 20) _selSize = 20;

            if (_selX < _imgOffsetX) _selX = _imgOffsetX;
            if (_selY < _imgOffsetY) _selY = _imgOffsetY;
            if (_selX + _selSize > _imgOffsetX + _imgRenderedW)
                _selX = _imgOffsetX + _imgRenderedW - _selSize;
            if (_selY + _selSize > _imgOffsetY + _imgRenderedH)
                _selY = _imgOffsetY + _imgRenderedH - _selSize;
        }

        #region 鼠标交互

        private void OverlayCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Point pos = e.GetPosition(OverlayCanvas);

            // 检查是否点击了缩放手柄
            double handleLeft = _selX + _selSize - 6;
            double handleTop = _selY + _selSize - 6;
            if (pos.X >= handleLeft - 4 && pos.X <= handleLeft + 16 &&
                pos.Y >= handleTop - 4 && pos.Y <= handleTop + 16)
            {
                _dragMode = DragMode.Resize;
            }
            // 检查是否点击了选择框内部
            else if (pos.X >= _selX && pos.X <= _selX + _selSize &&
                     pos.Y >= _selY && pos.Y <= _selY + _selSize)
            {
                _dragMode = DragMode.Move;
            }
            else
            {
                // 点击空白区域：将选择框中心移到点击位置
                _selX = pos.X - _selSize / 2;
                _selY = pos.Y - _selSize / 2;
                ClampSelection();
                UpdateOverlay();
                _dragMode = DragMode.Move;
            }

            if (_dragMode != DragMode.None)
            {
                _dragStart = pos;
                _dragOrigX = _selX;
                _dragOrigY = _selY;
                _dragOrigSize = _selSize;
                OverlayCanvas.CaptureMouse();
            }
        }

        private void OverlayCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_dragMode == DragMode.None) return;
            Point pos = e.GetPosition(OverlayCanvas);
            double dx = pos.X - _dragStart.X;
            double dy = pos.Y - _dragStart.Y;

            if (_dragMode == DragMode.Move)
            {
                _selX = _dragOrigX + dx;
                _selY = _dragOrigY + dy;
                ClampSelection();
            }
            else if (_dragMode == DragMode.Resize)
            {
                // 取 dx/dy 最大值保持 1:1
                double delta = Math.Max(dx, dy);
                double newSize = _dragOrigSize + delta;
                double maxSel = Math.Min(_imgRenderedW, _imgRenderedH);
                if (newSize > maxSel) newSize = maxSel;
                if (newSize < 20) newSize = 20;
                // 不能超出图片右下边界
                double maxX = _imgOffsetX + _imgRenderedW;
                double maxY = _imgOffsetY + _imgRenderedH;
                if (_dragOrigX + newSize > maxX) newSize = maxX - _dragOrigX;
                if (_dragOrigY + newSize > maxY) newSize = maxY - _dragOrigY;
                _selSize = Math.Max(20, newSize);
            }

            UpdateOverlay();
        }

        private void OverlayCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _dragMode = DragMode.None;
            OverlayCanvas.ReleaseMouseCapture();
        }

        #endregion

        #region 按钮事件

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 将显示坐标转换为图片像素坐标
                double imgX = (_selX - _imgOffsetX) / _renderScale;
                double imgY = (_selY - _imgOffsetY) / _renderScale;
                double imgSize = _selSize / _renderScale;

                int ix = (int)Math.Round(imgX);
                int iy = (int)Math.Round(imgY);
                int iw = (int)Math.Round(imgSize);
                int ih = (int)Math.Round(imgSize);

                // 边界保护
                if (iw < 1 || ih < 1)
                {
                    MessageBox.Show("裁剪区域无效，请重新选择。", "裁剪失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (ix < 0) { iw += ix; ix = 0; }
                if (iy < 0) { ih += iy; iy = 0; }
                if (ix + iw > _sourceImage.PixelWidth) iw = _sourceImage.PixelWidth - ix;
                if (iy + ih > _sourceImage.PixelHeight) ih = _sourceImage.PixelHeight - iy;
                if (iw < 1 || ih < 1)
                {
                    MessageBox.Show("裁剪区域无效，请重新选择。", "裁剪失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // 裁剪
                var cropped = new CroppedBitmap(_sourceImage, new Int32Rect(ix, iy, iw, ih));

                // 缩放至 100x100
                double scaleX = 100.0 / iw;
                double scaleY = 100.0 / ih;
                var transformed = new TransformedBitmap(cropped, new ScaleTransform(scaleX, scaleY));

                // 冻结以便跨线程使用
                if (transformed.CanFreeze) transformed.Freeze();
                Result = transformed;

                Debug.WriteLine($"[CropImageDialog] 裁剪完成：({ix},{iy}) {iw}x{ih} -> 100x100");
                DialogResult = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CropImageDialog] 裁剪失败：{ex.Message}");
                MessageBox.Show("裁剪失败，请重试。", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Result = null;
            DialogResult = false;
        }

        private void BtnReselect_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "图片文件|*.png;*.jpg;*.jpeg|所有文件|*.*",
                Title = "选择新的图片"
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                string sourcePath = dialog.FileName;

                if (!ImageImportHelper.IsValidImage(sourcePath, out string error))
                {
                    MessageBox.Show(error, "图片无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var newImage = BitmapFrame.Create(new Uri(sourcePath, UriKind.Absolute));
                if (newImage.CanFreeze) newImage.Freeze();
                _sourceImage = newImage;
                SourceImage.Source = newImage;

                CalculateImageLayout();
                InitSelection();
                UpdateOverlay();
                Debug.WriteLine($"[CropImageDialog] 重新选择图片：{sourcePath}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CropImageDialog] 重新选择图片失败：{ex.Message}");
                MessageBox.Show("图片加载失败，请选择有效的 PNG/JPG 图片。", "加载失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        #endregion
    }
}
