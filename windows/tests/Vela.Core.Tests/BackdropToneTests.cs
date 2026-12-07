using Vela.Core;

namespace Vela.Core.Tests;

public class BackdropToneTests
{
    /// <summary>鲜红海报：色相保留，亮度压到固定暗区间，饱和度封顶。</summary>
    [Fact]
    public void KeepsHueAndDarkensBrightColor()
    {
        var tone = Assert.NotNull(BackdropTone.DarkTone(0.9, 0.1, 0.1));
        Assert.Equal(0, tone.Hue, 3);
        Assert.Equal(BackdropTone.MaxSaturation, tone.Saturation);
        Assert.Equal(BackdropTone.Brightness, tone.Brightness);
    }

    [Fact]
    public void BlueHue()
    {
        var tone = Assert.NotNull(BackdropTone.DarkTone(0.1, 0.2, 0.6));
        Assert.Equal(0.6333, tone.Hue, 3);
    }

    [Fact]
    public void LowSaturationKeepsMutedTone()
    {
        var tone = Assert.NotNull(BackdropTone.DarkTone(0.5, 0.45, 0.4));
        Assert.True(tone.Saturation < 0.25);
    }

    /// <summary>灰色 / 黑白海报不上色，回退纯黑背景。</summary>
    [Fact]
    public void GrayPosterHasNoTone()
    {
        Assert.Null(BackdropTone.DarkTone(0.5, 0.5, 0.49));
        Assert.Null(BackdropTone.DarkTone(0, 0, 0));
    }
}
