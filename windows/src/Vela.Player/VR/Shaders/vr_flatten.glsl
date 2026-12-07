//!HOOK MAIN
//!BIND HOOKED
//!DESC VR flatten to rectilinear 2D
//!WIDTH OUTPUT.w
//!HEIGHT OUTPUT.h

// 源自 JellyCine vr_flatten.glsl，保留投影数学；以下参数由宿主校验后写入。
// 水平朝向（度）。
#define YAW __YAW__
// 垂直朝向（度）。
#define PITCH __PITCH__
// 输出视场角（50–150 度），沿画面长边计。
#define D_FOV __D_FOV__
// 输出画面宽高比（宽 / 高）。由宿主按显示区域给出：mpv 的 target_size 在部分输出配置下为 0，不能依赖。
#define ASPECT __ASPECT__
// 输入视场角（180/360 或鱼眼 190/200/220 度）。
#define ID_FOV __ID_FOV__
// 投影类型：0 半球、1 全球、2 鱼眼。
#define PROJ_MODE __PROJ_MODE__
// 立体排布：0 单目、1 左右、2 上下。
#define STEREO_MODE __STEREO_MODE__

#define PI 3.14159265359

// 将单眼归一化坐标 uv 转成源帧坐标；双目取左眼/上眼，返回可采样坐标，无副作用。
vec2 stereoUv(vec2 uv) {
    if (STEREO_MODE > 1.5) {
        uv.y = uv.y * 0.5;
    } else if (STEREO_MODE > 0.5) {
        uv.x = uv.x * 0.5;
    }
    return uv;
}

// 将单位视线 dir 按源水平视场角 srcFov（度）映射到等距柱状纹理；返回坐标可越界，由 hook 裁剪。
vec2 dirToEquirect(vec3 dir, float srcFov) {
    float lon = atan(dir.x, dir.z);
    float lat = asin(clamp(dir.y, -1.0, 1.0));
    float halfLon = radians(srcFov) * 0.5;
    return vec2(lon / (2.0 * halfLon) + 0.5, lat / PI + 0.5);
}

// 按反投影算法将单位视线 dir 映射到鱼眼纹理，srcFov 单位度；视场边缘对应像圈半径 0.5，超出像圈返回越界坐标以裁黑。
vec2 dirToFisheye(vec3 dir, float srcFov) {
    float theta = acos(clamp(dir.z, -1.0, 1.0));
    float r = theta / radians(srcFov);
    if (r > 0.5) return vec2(-1.0);
    float mag = length(dir.xy);
    vec2 n = mag > 1e-6 ? dir.xy / mag : vec2(0.0);
    return n * r + 0.5;
}

// MPV 主画面 hook，无显式入参；根据宿主参数返回展平后的 RGBA，超出源视场返回透明黑。
vec4 hook() {
    // 按输出宽高比和视场角构造当前像素对应的单位视线。
    vec2 ndc = HOOKED_pos * 2.0 - 1.0;
    ndc.x *= ASPECT;
    // 视场角沿长边：宽屏按宽度计算，竖屏按高度计算（与 macOS 版一致）。
    float tanHalf = tan(radians(D_FOV) * 0.5) / max(ASPECT, 1.0);
    vec3 dir = normalize(vec3(ndc.x * tanHalf, ndc.y * tanHalf, 1.0));

    // 先应用俯仰再应用水平旋转，保持与源端相同的视角顺序。
    float cy = cos(radians(YAW));
    float sy = sin(radians(YAW));
    float cp = cos(radians(PITCH));
    float sp = sin(radians(PITCH));
    vec3 pitched = vec3(dir.x, dir.y * cp - dir.z * sp, dir.y * sp + dir.z * cp);
    vec3 look = vec3(pitched.x * cy + pitched.z * sy, pitched.y, -pitched.x * sy + pitched.z * cy);

    // 根据投影类型反查源纹理坐标，再选取对应单眼图像。
    vec2 uv;
    if (PROJ_MODE > 1.5) {
        uv = dirToFisheye(look, ID_FOV);
    } else {
        float srcFov = PROJ_MODE > 0.5 ? 360.0 : max(ID_FOV, 1.0);
        uv = dirToEquirect(look, srcFov);
    }

    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) {
        return vec4(0.0);
    }
    return HOOKED_tex(stereoUv(uv));
}
