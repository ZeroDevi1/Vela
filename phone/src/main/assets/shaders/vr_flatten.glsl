__LOOK_PARAMS__//!HOOK MAIN
//!BIND HOOKED
//!DESC VR flatten to rectilinear 2D
//!WIDTH OUTPUT.w
//!HEIGHT OUTPUT.h

__LOOK_DEFINES__
#define ID_FOV __ID_FOV__
#define PROJ_MODE __PROJ_MODE__
#define STEREO_MODE __STEREO_MODE__

#define PI 3.14159265359
#define INV_PI 0.31830988618
#define DEG2RAD 0.01745329252
#define EQUIRECT_INV_FOV (1.0 / ((PROJ_MODE > 0.5 ? 360.0 : max(ID_FOV, 1.0)) * DEG2RAD))
#define FISHEYE_INV_HALF_FOV (0.5 / (max(ID_FOV, 1.0) * DEG2RAD))
#define STEREO_SCALE vec2(STEREO_MODE > 0.5 && STEREO_MODE < 1.5 ? 0.5 : 1.0, STEREO_MODE > 1.5 ? 0.5 : 1.0)

vec2 dirToEquirect(vec3 dir) {
    float lon = atan(dir.x, dir.z);
    float lat = asin(clamp(dir.y, -1.0, 1.0));
    return vec2(lon * EQUIRECT_INV_FOV + 0.5, lat * INV_PI + 0.5);
}

vec2 dirToFisheye(vec3 dir) {
    float theta = acos(clamp(dir.z, -1.0, 1.0));
    float r = theta * FISHEYE_INV_HALF_FOV;
    float mag2 = dot(dir.xy, dir.xy);
    float invMag = mag2 > 1e-12 ? inversesqrt(mag2) : 0.0;
    return dir.xy * (invMag * r) + 0.5;
}

vec4 hook() {
    float aspect = target_size.x / max(target_size.y, 1.0);
    // D_FOV 是画面长边方向的视场角（与头显 FOV 的习惯一致）；按竖直方向算会让宽屏横向视场过大、主体显得很远。
    float tanHalf = tan(D_FOV * (0.5 * DEG2RAD)) / max(aspect, 1.0);
    float cy = cos(YAW * DEG2RAD);
    float sy = sin(YAW * DEG2RAD);
    float cp = cos(PITCH * DEG2RAD);
    float sp = sin(PITCH * DEG2RAD);

    vec2 ndc = HOOKED_pos * 2.0 - 1.0;
    vec3 dir = normalize(vec3(ndc.x * (aspect * tanHalf), ndc.y * tanHalf, 1.0));
    vec3 pitched = vec3(dir.x, dir.y * cp - dir.z * sp, dir.y * sp + dir.z * cp);
    vec3 look = vec3(pitched.x * cy + pitched.z * sy, pitched.y, -pitched.x * sy + pitched.z * cy);

    vec2 uv;
    if (PROJ_MODE > 1.5) {
        uv = dirToFisheye(look);
    } else {
        uv = dirToEquirect(look);
    }

    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) {
        return vec4(0.0, 0.0, 0.0, 1.0);
    }
    // 不用 HOOKED_tex：Adreno 预处理器不会把 HOOKED_tex -> MAINPRESUB_tex(pos) 这种
    // "对象宏指向函数宏"继续展开，整个 hook 编译失败并被 libplacebo 禁用。
    return textureLod(HOOKED_raw, uv * STEREO_SCALE, 0.0) * HOOKED_mul;
}
