using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Stillward.VideoWorkbench;

internal sealed class AudioWaveformView : Grid
{
    private readonly TextBlock titleText = new TextBlock
    {
        FontSize = 14.0,
        FontWeight = FontWeights.SemiBold
    };
    private readonly TextBlock messageText = new TextBlock
    {
        FontSize = 12.0,
        Opacity = 0.72,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly TextBlock footerText = new TextBlock
    {
        FontSize = 11.0,
        Opacity = 0.68
    };
    private readonly Canvas plot = new Canvas
    {
        Height = 80.0,
        MinHeight = 68.0
    };
    private readonly Border plotBackground = new Border
    {
        CornerRadius = new CornerRadius(8.0),
        BorderThickness = new Thickness(1.0),
        Padding = new Thickness(8.0, 5.0, 8.0, 5.0)
    };
    private readonly Polygon waveform = new Polygon
    {
        Fill = new SolidColorBrush(Color.FromArgb(72, 52, 183, 235)),
        Stroke = new SolidColorBrush(Color.FromArgb(235, 64, 190, 242)),
        StrokeThickness = 1.25
    };
    private readonly Line centerAxis = new Line
    {
        Stroke = new SolidColorBrush(Color.FromArgb(45, 160, 175, 190)),
        StrokeThickness = 1.0
    };

    private float[]? samples;
    private float amplitudeScale = 1.0f;
    private double sampleDuration;
    private double durationScale;
    private string title;

    public AudioWaveformView(string title)
    {
        this.title = title;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowSpacing = 6.0;
        HorizontalAlignment = HorizontalAlignment.Stretch;

        titleText.Text = title;
        plot.Children.Add(centerAxis);
        plot.Children.Add(waveform);
        plotBackground.Child = plot;
        ApplyThemeBrushes();

        Children.Add(titleText);
        Grid.SetRow(plotBackground, 1);
        Children.Add(plotBackground);
        messageText.Text = "选择含音频的素材后提取波形";
        Grid.SetRow(messageText, 2);
        Children.Add(messageText);
        Grid.SetRow(footerText, 3);
        Children.Add(footerText);

        SizeChanged += (_, _) => Redraw();
        plot.SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => ApplyThemeBrushes();
    }

    public string Title
    {
        get => title;
        set
        {
            title = value;
            titleText.Text = value;
        }
    }

    public void SetMessage(string message)
    {
        samples = null;
        sampleDuration = 0.0;
        messageText.Text = message;
        messageText.Visibility = Visibility.Visible;
        footerText.Text = string.Empty;
        waveform.Points.Clear();
    }

    public void SetWaveform(WaveformData? data, float commonPeak, double commonDuration)
    {
        if (data == null || data.Peaks.Length == 0)
        {
            SetMessage("选择含音频的素材后显示采样波形");
            return;
        }
        samples = data.Peaks;
        sampleDuration = data.DurationSeconds;
        amplitudeScale = commonPeak > 0.00001f ? commonPeak : 1.0f;
        durationScale = Math.Max(data.DurationSeconds, commonDuration);
        messageText.Visibility = Visibility.Collapsed;
        footerText.Text = $"00:00 – {FormatTime(data.DurationSeconds)}   ·   统一峰值刻度 {amplitudeScale:0.00}";
        Redraw();
    }

    private void ApplyThemeBrushes()
    {
        bool light = ActualTheme == ElementTheme.Light;
        plotBackground.Background = new SolidColorBrush(light
            ? Color.FromArgb(255, 241, 245, 249)
            : Color.FromArgb(255, 20, 23, 28));
        plotBackground.BorderBrush = new SolidColorBrush(light
            ? Color.FromArgb(255, 214, 222, 232)
            : Color.FromArgb(255, 45, 52, 62));
        waveform.Fill = new SolidColorBrush(light
            ? Color.FromArgb(78, 0, 120, 212)
            : Color.FromArgb(72, 56, 189, 248));
        waveform.Stroke = new SolidColorBrush(light
            ? Color.FromArgb(235, 0, 103, 192)
            : Color.FromArgb(235, 76, 198, 248));
    }

    private void Redraw()
    {
        waveform.Points.Clear();
        if (plot.ActualWidth <= 8.0 || plot.ActualHeight <= 8.0) return;

        double center = plot.ActualHeight / 2.0;
        centerAxis.X1 = 0;
        centerAxis.X2 = plot.ActualWidth;
        centerAxis.Y1 = center;
        centerAxis.Y2 = center;

        if (samples == null || samples.Length == 0) return;

        double availableWidth = Math.Max(1.0, plot.ActualWidth - 4.0);
        double fraction = durationScale > 0.0 ? Math.Clamp(sampleDuration / durationScale, 0.01, 1.0) : 1.0;
        double width = availableWidth * fraction;
        double amplitude = Math.Max(2.0, center - 4.0);

        PointCollection points = new PointCollection();
        if (samples.Length == 1)
        {
            double dy = Math.Clamp(samples[0] / amplitudeScale, 0.0f, 1.0f) * amplitude;
            points.Add(new Point(0.0, center - dy));
            points.Add(new Point(width, center - dy));
            points.Add(new Point(width, center + dy));
            points.Add(new Point(0.0, center + dy));
            points.Add(new Point(0.0, center - dy));
        }
        else
        {
            for (int index = 0; index < samples.Length; index++)
            {
                double x = (double)index / (samples.Length - 1) * width;
                double y = center - Math.Clamp(samples[index] / amplitudeScale, 0.0f, 1.0f) * amplitude;
                points.Add(new Point(x, y));
            }
            for (int index = samples.Length - 1; index >= 0; index--)
            {
                double x = (double)index / (samples.Length - 1) * width;
                double y = center + Math.Clamp(samples[index] / amplitudeScale, 0.0f, 1.0f) * amplitude;
                points.Add(new Point(x, y));
            }
            if (points.Count > 0) points.Add(points[0]);
        }
        waveform.Points = points;
    }

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0.0) seconds = 0.0;
        TimeSpan value = TimeSpan.FromSeconds(seconds);
        return value.TotalHours >= 1.0
            ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }
}
