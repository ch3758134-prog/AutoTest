using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Font metrics complement, but cannot replace, actual DPI screenshots.
/// Checks the narrowest headers the operator previously reported as clipped.
/// </summary>
public sealed class ChineseCanHeaderMetricsTests
{
    [Fact]
    public void CanMonitorChineseHeadingsFitAt100125And150PercentDpi()
    {
        var theme = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "UiAuditContracts", "Desktop", "Themes", "Tokens", "Typography.xaml"));
        var family = theme.Descendants().Single(element =>
            element.Name.LocalName == "FontFamily" &&
            element.Attributes().Any(a => a.Name.LocalName == "Key" &&
                a.Value == "UiFont")).Value;
        Assert.Contains("Microsoft YaHei UI", family);

        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                var typeface = new Typeface(new FontFamily("Microsoft YaHei UI"),
                    FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
                foreach (var dpi in new[] { 1.0, 1.25, 1.5 })
                {
                    foreach (var (heading, width) in new[]
                    {
                        (Heading: "时间", Width: 73.0),
                        (Heading: "ID", Width: 83.0),
                        (Heading: "DATA", Width: 146.0),
                        (Heading: "次数", Width: 54.0)
                    })
                    {
                        var text = new FormattedText(heading,
                            CultureInfo.GetCultureInfo("zh-CN"),
                            FlowDirection.LeftToRight, typeface, 12,
                            Brushes.Black, dpi);
                        // Horizontal padding=6 on both sides + borders.
                        Assert.True(text.WidthIncludingTrailingWhitespace + 14 <= width,
                            $"{heading} clips at {dpi:P0}: {text.WidthIncludingTrailingWhitespace:F1} / {width}");
                        // Vertical padding=3 on both sides + borders.
                        Assert.True(text.Height + 8 <= 36,
                            $"{heading} clips vertically at {dpi:P0}: {text.Height:F1} / 36");
                    }
                }
            }
            catch (Exception error) { failure = error; }
        });
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        worker.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
