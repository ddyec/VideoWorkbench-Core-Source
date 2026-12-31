using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Stillward.VideoWorkbench;

public sealed record VisualBoxModel(
    string Id,
    int X,
    int Y,
    int Width,
    int Height,
    string Label,
    Color AccentColor,
    bool IsSelected);

/// <summary>
/// Interactive bounding-box overlay drawn directly on top of the video preview.
/// Supports smooth live dragging and 4-corner resizing without breaking pointer capture.
/// </summary>
internal sealed class VisualBoxOverlay : Canvas
{
    private enum DragMode
    {
        None,
        Move,
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight
    }

    private sealed class BoxVisual
    {
        public required Border Rect { get; init; }
        public required Border Badge { get; init; }
        public required TextBlock BadgeText { get; init; }
        public Border? HandleTL { get; set; }
        public Border? HandleTR { get; set; }
        public Border? HandleBL { get; set; }
        public Border? HandleBR { get; set; }
    }

    private readonly List<VisualBoxModel> boxes = new List<VisualBoxModel>();
    private readonly Dictionary<string, BoxVisual> visuals = new Dictionary<string, BoxVisual>();
    private Rect imageRect;
    private double scale;
    private int sourceWidth;
    private int sourceHeight;
    private double? lockedAspectRatio;

    private uint? activePointerId;
    private string? activeBoxId;
    private DragMode dragMode = DragMode.None;
    private Point dragStartCanvasPoint;
    private VisualBoxModel? dragStartBox;

    public event Action<string>? BoxSelected;
    public event Action<string, int, int, int, int>? BoxChanged;

    public VisualBoxOverlay()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = null;
    }

    public double? LockedAspectRatio
    {
        get => lockedAspectRatio;
        set => lockedAspectRatio = value;
    }

    public bool IsDragging => activePointerId.HasValue;

    public void UpdateGeometry(Rect previewImageRect, double previewScale, int videoWidth, int videoHeight)
    {
        imageRect = previewImageRect;
        scale = previewScale;
        sourceWidth = videoWidth;
        sourceHeight = videoHeight;
        if (!IsDragging) RenderBoxes();
    }

    public void SetBoxes(IEnumerable<VisualBoxModel> items)
    {
        boxes.Clear();
        boxes.AddRange(items);
        if (IsDragging)
        {
            foreach (VisualBoxModel box in boxes)
            {
                if (visuals.TryGetValue(box.Id, out BoxVisual? vis))
                {
                    PositionVisual(box, vis);
                }
            }
            return;
        }
        RenderBoxes();
    }

    public void Clear()
    {
        boxes.Clear();
        visuals.Clear();
        Children.Clear();
        Visibility = Visibility.Collapsed;
    }

    private void RenderBoxes()
    {
        Children.Clear();
        visuals.Clear();
        if (boxes.Count == 0 || scale <= 0.0 || sourceWidth <= 0 || sourceHeight <= 0)
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        Visibility = Visibility.Visible;

        foreach (VisualBoxModel box in boxes)
        {
            Color accent = box.AccentColor;
            Border rect = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(box.IsSelected ? (byte)64 : (byte)36, accent.R, accent.G, accent.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(box.IsSelected ? (byte)255 : (byte)180, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(box.IsSelected ? 2.0 : 1.5),
                CornerRadius = new CornerRadius(2.0)
            };
            ToolTipService.SetToolTip(rect, "拖动移动区域，拖动四角手柄调整大小");

            string boxId = box.Id;
            rect.PointerPressed += (_, e) => BeginDrag(rect, boxId, DragMode.Move, e);
            rect.PointerMoved += (_, e) => ContinueDrag(e);
            rect.PointerReleased += (_, e) => EndDrag(rect, e);
            rect.PointerCanceled += (_, e) => EndDrag(rect, e);
            Children.Add(rect);

            TextBlock badgeText = new TextBlock
            {
                FontSize = 11.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White)
            };
            Border badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(224, 18, 22, 28)),
                BorderBrush = new SolidColorBrush(accent),
                BorderThickness = new Thickness(1.0),
                CornerRadius = new CornerRadius(4.0),
                Padding = new Thickness(6.0, 2.0, 6.0, 2.0),
                IsHitTestVisible = false,
                Child = badgeText
            };
            Children.Add(badge);

            BoxVisual vis = new BoxVisual
            {
                Rect = rect,
                Badge = badge,
                BadgeText = badgeText
            };

            if (box.IsSelected)
            {
                vis.HandleTL = CreateHandle(boxId, DragMode.TopLeft, accent);
                vis.HandleTR = CreateHandle(boxId, DragMode.TopRight, accent);
                vis.HandleBL = CreateHandle(boxId, DragMode.BottomLeft, accent);
                vis.HandleBR = CreateHandle(boxId, DragMode.BottomRight, accent);
                Children.Add(vis.HandleTL);
                Children.Add(vis.HandleTR);
                Children.Add(vis.HandleBL);
                Children.Add(vis.HandleBR);
            }

            visuals[boxId] = vis;
            PositionVisual(box, vis);
        }
    }

    private void PositionVisual(VisualBoxModel box, BoxVisual vis)
    {
        double left = imageRect.X + box.X * scale;
        double top = imageRect.Y + box.Y * scale;
        double width = Math.Max(14.0, box.Width * scale);
        double height = Math.Max(14.0, box.Height * scale);

        vis.Rect.Width = width;
        vis.Rect.Height = height;
        SetLeft(vis.Rect, left);
        SetTop(vis.Rect, top);

        vis.BadgeText.Text = $"{box.Label} · {box.X},{box.Y} ({box.Width}×{box.Height})";
        SetLeft(vis.Badge, Math.Max(imageRect.X, left));
        SetTop(vis.Badge, top >= imageRect.Y + 24.0 ? top - 24.0 : top + 4.0);

        const double half = 6.0;
        if (vis.HandleTL != null) { SetLeft(vis.HandleTL, left - half); SetTop(vis.HandleTL, top - half); }
        if (vis.HandleTR != null) { SetLeft(vis.HandleTR, left + width - half); SetTop(vis.HandleTR, top - half); }
        if (vis.HandleBL != null) { SetLeft(vis.HandleBL, left - half); SetTop(vis.HandleBL, top + height - half); }
        if (vis.HandleBR != null) { SetLeft(vis.HandleBR, left + width - half); SetTop(vis.HandleBR, top + height - half); }
    }

    private Border CreateHandle(string boxId, DragMode mode, Color accent)
    {
        Border handle = new Border
        {
            Width = 12.0,
            Height = 12.0,
            CornerRadius = new CornerRadius(6.0),
            Background = new SolidColorBrush(Colors.White),
            BorderBrush = new SolidColorBrush(accent),
            BorderThickness = new Thickness(2.0)
        };
        handle.PointerPressed += (_, e) => BeginDrag(handle, boxId, mode, e);
        handle.PointerMoved += (_, e) => ContinueDrag(e);
        handle.PointerReleased += (_, e) => EndDrag(handle, e);
        handle.PointerCanceled += (_, e) => EndDrag(handle, e);
        return handle;
    }

    private void BeginDrag(UIElement capturer, string boxId, DragMode mode, PointerRoutedEventArgs e)
    {
        VisualBoxModel? target = boxes.Find(b => b.Id == boxId);
        if (target == null) return;

        activeBoxId = boxId;
        dragMode = mode;
        dragStartBox = target;
        dragStartCanvasPoint = e.GetCurrentPoint(this).Position;
        activePointerId = e.Pointer.PointerId;
        capturer.CapturePointer(e.Pointer);
        if (!target.IsSelected)
        {
            BoxSelected?.Invoke(boxId);
        }
        e.Handled = true;
    }

    private void ContinueDrag(PointerRoutedEventArgs e)
    {
        if (activePointerId != e.Pointer.PointerId || dragStartBox == null || activeBoxId == null || scale <= 0.0)
        {
            return;
        }

        Point current = e.GetCurrentPoint(this).Position;
        int dx = (int)Math.Round((current.X - dragStartCanvasPoint.X) / scale);
        int dy = (int)Math.Round((current.Y - dragStartCanvasPoint.Y) / scale);

        const int minSize = 16;
        int x = dragStartBox.X;
        int y = dragStartBox.Y;
        int w = dragStartBox.Width;
        int h = dragStartBox.Height;

        switch (dragMode)
        {
            case DragMode.Move:
                x = Math.Clamp(dragStartBox.X + dx, 0, Math.Max(0, sourceWidth - w));
                y = Math.Clamp(dragStartBox.Y + dy, 0, Math.Max(0, sourceHeight - h));
                break;

            case DragMode.BottomRight:
                w = Math.Clamp(dragStartBox.Width + dx, minSize, sourceWidth - x);
                h = Math.Clamp(dragStartBox.Height + dy, minSize, sourceHeight - y);
                ApplyAspectLock(ref w, ref h, sourceWidth - x, sourceHeight - y);
                break;

            case DragMode.TopLeft:
                int right = dragStartBox.X + dragStartBox.Width;
                int bottom = dragStartBox.Y + dragStartBox.Height;
                x = Math.Clamp(dragStartBox.X + dx, 0, right - minSize);
                y = Math.Clamp(dragStartBox.Y + dy, 0, bottom - minSize);
                w = right - x;
                h = bottom - y;
                if (lockedAspectRatio.HasValue)
                {
                    ApplyAspectLock(ref w, ref h, right, bottom);
                    x = right - w;
                    y = bottom - h;
                }
                break;

            case DragMode.TopRight:
                int bottomTR = dragStartBox.Y + dragStartBox.Height;
                w = Math.Clamp(dragStartBox.Width + dx, minSize, sourceWidth - x);
                y = Math.Clamp(dragStartBox.Y + dy, 0, bottomTR - minSize);
                h = bottomTR - y;
                if (lockedAspectRatio.HasValue)
                {
                    ApplyAspectLock(ref w, ref h, sourceWidth - x, bottomTR);
                    y = bottomTR - h;
                }
                break;

            case DragMode.BottomLeft:
                int rightBL = dragStartBox.X + dragStartBox.Width;
                x = Math.Clamp(dragStartBox.X + dx, 0, rightBL - minSize);
                w = rightBL - x;
                h = Math.Clamp(dragStartBox.Height + dy, minSize, sourceHeight - y);
                if (lockedAspectRatio.HasValue)
                {
                    ApplyAspectLock(ref w, ref h, rightBL, sourceHeight - y);
                    x = rightBL - w;
                }
                break;
        }

        int idx = boxes.FindIndex(b => b.Id == activeBoxId);
        if (idx >= 0)
        {
            VisualBoxModel updated = boxes[idx] with { X = x, Y = y, Width = w, Height = h };
            boxes[idx] = updated;
            if (visuals.TryGetValue(activeBoxId, out BoxVisual? vis))
            {
                PositionVisual(updated, vis);
            }
            BoxChanged?.Invoke(activeBoxId, x, y, w, h);
        }
        e.Handled = true;
    }

    private void EndDrag(UIElement capturer, PointerRoutedEventArgs e)
    {
        if (activePointerId == e.Pointer.PointerId)
        {
            try { capturer.ReleasePointerCaptures(); } catch { }
            activePointerId = null;
            dragMode = DragMode.None;
            dragStartBox = null;
            RenderBoxes();
            e.Handled = true;
        }
    }

    private void ApplyAspectLock(ref int w, ref int h, int maxW, int maxH)
    {
        if (!lockedAspectRatio.HasValue || lockedAspectRatio.Value <= 0.01) return;
        double ar = lockedAspectRatio.Value;
        int desiredH = Math.Max(16, (int)Math.Round(w / ar));
        if (desiredH > maxH)
        {
            desiredH = maxH;
            w = Math.Clamp((int)Math.Round(desiredH * ar), 16, maxW);
        }
        h = desiredH;
    }
}
