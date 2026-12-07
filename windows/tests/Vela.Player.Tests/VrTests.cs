namespace Vela.Player.Tests;

/// <summary>与 macOS 版 <c>VRLayoutParserTests</c> 逐项对应（Vela-iOS <c>c64b4ae</c>）。</summary>
public class VRLayoutParserTests
{
    private static readonly VRLayout Sbs180 = new(VRProjectionKind.HalfEquirect, VRStereo.SideBySide, 180);

    [Fact]
    public void RequiresProjectionToken()
    {
        Assert.Null(VRLayoutParser.Parse(itemName: "180 Days"));
        Assert.Null(VRLayoutParser.Parse(mediaSourcePath: "/movies/Avatar.2009.mkv"));
    }

    [Fact]
    public void DetectsProjectionAndStereoFromFileName()
    {
        Assert.Equal(Sbs180, VRLayoutParser.Parse(mediaSourcePath: "/vr/clip_VR180_SBS.mp4"));
        Assert.Equal(new VRLayout(VRProjectionKind.Fisheye, VRStereo.SideBySide, 200), VRLayoutParser.Parse(mediaSourcePath: "/vr/scene_MKX200_LR.mp4"));
        // Windows 路径分隔符。
        Assert.Equal(Sbs180, VRLayoutParser.Parse(mediaSourcePath: @"D:\vr\clip_VR180_SBS.mp4"));
    }

    [Fact]
    public void StudioCodesAreHalfEquirect()
    {
        Assert.Equal(VRProjectionKind.HalfEquirect, VRLayoutParser.Parse(itemName: "SIVR-123 something")?.Projection);
        foreach (var path in (string[])["/vr/1sivr00123-cd1.mp4", "h_1155crvr00123.mp4", "3DSVR-0456-A.mp4", "URVRSP-123.mp4", "VRKM-1234-cd2.mp4"])
        {
            Assert.Equal(VRProjectionKind.HalfEquirect, VRLayoutParser.Parse(mediaSourcePath: path)?.Projection);
        }
    }

    [Fact]
    public void StandaloneVrWord()
    {
        Assert.Equal(VRProjectionKind.HalfEquirect, VRLayoutParser.Parse(itemName: "某作品 【VR】 前編")?.Projection);
        Assert.Equal(VRProjectionKind.HalfEquirect, VRLayoutParser.Parse(mediaSourcePath: "Title_8KVR_part1.mp4")?.Projection);
        Assert.Equal(VRProjectionKind.HalfEquirect, VRLayoutParser.Parse(mediaSourcePath: "Title VR.mp4")?.Projection);
        // 名字带 VR 但尺寸是 16:9：已转成平面的片。
        Assert.Null(VRLayoutParser.Parse(itemName: "SIVR-357 【VR】可愛い", videoWidth: 3840, videoHeight: 2160));
    }

    [Fact]
    public void Explicit360WinsOverStudioCode() =>
        Assert.Equal(VRProjectionKind.Equirect, VRLayoutParser.Parse(mediaSourcePath: "Travel_vr360.mp4")?.Projection);

    [Fact]
    public void IgnoresWordsMerelyContainingVr()
    {
        Assert.Null(VRLayoutParser.Parse(mediaSourcePath: "/movies/Overdrive (2017).mkv"));
        Assert.Null(VRLayoutParser.Parse(mediaSourcePath: "/movies/DVR Recording.ts", videoWidth: 1920, videoHeight: 1080));
        Assert.Null(VRLayoutParser.Parse(itemName: "Silver Linings"));
    }

    [Fact]
    public void AspectRatioValidatesAndInfersStereo()
    {
        Assert.Null(VRLayoutParser.Parse(mediaSourcePath: "/vr/clip_vr180.mp4", videoWidth: 3840, videoHeight: 2160));
        // 360° 单眼 2:1，上下排布后为 1:1。
        Assert.Equal(VRStereo.TopBottom, VRLayoutParser.Parse(mediaSourcePath: "/vr/tour_360.mp4", videoWidth: 4096, videoHeight: 4096)?.Stereo);
        // 声明的排布与尺寸不符时以尺寸为准：180° 左右排布应为 2:1，这里是 1:1（单眼）。
        Assert.Equal(VRStereo.Mono, VRLayoutParser.Parse(mediaSourcePath: "/vr/clip_VR180_SBS.mp4", videoWidth: 4096, videoHeight: 4096)?.Stereo);
    }

    [Fact]
    public void TagsAndVideo3DFormatFillGaps()
    {
        Assert.Equal(VRStereo.TopBottom, VRLayoutParser.Parse(tags: ["vr180"], video3DFormat: "FullTopAndBottom")?.Stereo);
        // 只有 Video3DFormat、没有任何投影标记：普通 3D 电影，不是 VR。
        Assert.Null(VRLayoutParser.Parse(itemName: "Avatar", video3DFormat: "HalfSideBySide"));
    }
}

public class VRViewStateTests
{
    private static readonly VRLayout Sbs180 = new(VRProjectionKind.HalfEquirect, VRStereo.SideBySide, 180);
    private static readonly VRLayout Mono360 = new(VRProjectionKind.Equirect, VRStereo.Mono, 360);

    [Fact]
    public void DragClampsAndPanoramaWraps()
    {
        Assert.Equal(90, new VRViewState().Drag(-10_000, 0, 1000, 500, Sbs180).Yaw);
        Assert.True(new VRViewState(Yaw: 170).Drag(-200, 0, 1000, 500, Mono360).Yaw < 0);
        // 向右拖，视线向左转；向下拖，视线向上转。
        var dragged = new VRViewState().Drag(100, 50, 1000, 500, Sbs180);
        Assert.True(dragged.Yaw < 0);
        Assert.True(dragged.Pitch > 0);
    }

    [Fact]
    public void RotateClampsPitchAndYaw()
    {
        var state = new VRViewState().Rotate(120, 200, Sbs180);
        Assert.Equal(90, state.Yaw);
        Assert.Equal(90, state.Pitch);
    }

    [Fact]
    public void ZoomClamps()
    {
        Assert.Equal(VRViewport.MinOutputFov, new VRViewState().Zoom(100).OutputFov);
        Assert.Equal(VRViewport.MaxOutputFov, new VRViewState().Zoom(0.001).OutputFov);
        Assert.Equal(VRViewport.DefaultOutputFov, new VRViewState().Zoom(0).OutputFov);
    }

    /// <summary>着色器在 mpv 里运行时才编译；这里至少保证模板能取到且占位符全部被替换成数值。</summary>
    [Fact]
    public void ShaderTemplateIsFullyParameterized()
    {
        var source = VRShader.Build(new VRLayout(VRProjectionKind.Fisheye, VRStereo.TopBottom, 200), new VRViewState(Yaw: -12.5, Pitch: 30), aspect: 2);
        Assert.DoesNotContain("__", source);
        Assert.Contains("#define YAW -12.5", source);
        Assert.Contains("#define PITCH 30.0", source);
        Assert.Contains("#define ID_FOV 200.0", source);
        Assert.Contains("#define ASPECT 2.0", source);
        Assert.Contains("#define PROJ_MODE 2.0", source);
        Assert.Contains("#define STEREO_MODE 2.0", source);
    }
}
