__LOOK_PARAMS__//!HOOK MAIN
//!BIND HOOKED
//!DESC VR flatten to rectilinear 2D (mobile-optimized)
//!WIDTH OUTPUT.w
//!HEIGHT OUTPUT.h

__LOOK_DEFINES__
#define ID_FOV __ID_FOV__
#define PROJ_MODE __PROJ_MODE__
#define STEREO_MODE __STEREO_MODE__

#define PI 3.14159265359
#define HALF_PI 1.57079632679
#define INV_PI 0.31830988618
#define DEG2RAD 0.01745329252
#define EQUIRECT_INV_FOV (1.0 / ((PROJ_MODE > 0.5 ? 360.0 : max(ID_FOV, 1.0)) * DEG2RAD))
#define FISHEYE_INV_HALF_FOV (0.5 / (max(ID_FOV, 1.0) * DEG2RAD))
#define STEREO_SCALE vec2(STEREO_MODE > 0.5 && STEREO_MODE < 1.5 ? 0.5 : 1.0, STEREO_MODE > 1.5 ? 0.5 : 1.0)

// Abramowitz & Stegun 4.4.45 近似，最大误差 < 0.00007 rad（8K 下 < 0.1 像素），避免低端 GPU 的 SFU 瓶颈。
float fastAsin(float x) {
    float ax = min(abs(x), 1.0);
    float r = sqrt(max(0.0, 1.0 - ax));
    float poly = 1.5707288 + ax * (-0.2121144 + ax * (0.0742610 - ax * 0.0187293));
    float res = HALF_PI - r * poly;
    return x < 0.0 ? -res : res;
}

// 八分圆折返 + 极小极大奇次多项式，最大误差 < 0.00002 rad，完全绕开慢速 atan SFU 指令。
float fastAtan2(float y, float x) {
    float ax = abs(x);
    float ay = abs(y);
    float mn = min(ax, ay);
    float mx = max(ax, ay);
    float t = mx > 1e-12 ? (mn / mx) : 0.0;
    float t2 = t * t;
    float a = t * (0.9998660 + t2 * (-0.3302995 + t2 * (0.1801410 + t2 * (-0.0851330 + t2 * 0.0208351))));
    if (ay > ax) a = HALF_PI - a;
    if (x < 0.0) a = PI - a;
    return y < 0.0 ? -a : a;
}

vec2 dirToEquirect(vec3 look, float invLen) {
    float lon = fastAtan2(look.x, look.z);
    float lat = fastAsin(clamp(look.y * invLen, -1.0, 1.0));
    return vec2(lon * EQUIRECT_INV_FOV + 0.5, lat * INV_PI + 0.5);
}

vec2 dirToFisheye(vec3 look, float invLen) {
    float theta = HALF_PI - fastAsin(clamp(look.z * invLen, -1.0, 1.0));
    float r = theta * FISHEYE_INV_HALF_FOV;
    float mag2 = dot(look.xy, look.xy);
    float invMag = mag2 > 1e-12 ? inversesqrt(mag2) : 0.0;
    return look.xy * (invMag * r) + 0.5;
}

vec4 hook() {
    float aspect = target_size.x / max(target_size.y, 1.0);
    // D_FOV 是画面长边方向的视场角（与头显 FOV 的习惯一致）；按竖直方向算会让宽屏横向视场过大、主体显得很远。
    float tanHalf = tan(D_FOV * (0.5 * DEG2RAD)) / max(aspect, 1.0);
    float cy = cos(YAW * DEG2RAD);
    float sy = sin(YAW * DEG2RAD);
    float cp = cos(PITCH * DEG2RAD);
    float sp = sin(PITCH * DEG2RAD);

    // 直接用正交旋转基展开 R(yaw, pitch) * vec3(vx, vy, 1.0)，省去整步 normalize(dir) 与二次旋转。
    vec2 ndc = HOOKED_pos * 2.0 - 1.0;
    float vx = ndc.x * (aspect * tanHalf);
    float vy = ndc.y * tanHalf;
    float invLen = inversesqrt(vx * vx + vy * vy + 1.0);

    vec3 look = vec3(
        vx * cy + vy * (sp * sy) + cp * sy,
        vy * cp - sp,
        -vx * sy + vy * (sp * cy) + cp * cy
    );

    vec2 uv;
    if (PROJ_MODE > 1.5) {
        uv = dirToFisheye(look, invLen);
    } else {
        uv = dirToEquirect(look, invLen);
    }

    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) {
        return vec4(0.0, 0.0, 0.0, 1.0);
    }
    // 不用 HOOKED_tex：Adreno 预处理器不会把 HOOKED_tex -> MAINPRESUB_tex(pos) 这种
    // "对象宏指向函数宏"继续展开，整个 hook 编译失败并被 libplacebo 禁用。
    return textureLod(HOOKED_raw, uv * STEREO_SCALE, 0.0) * HOOKED_mul;
}
