// KuruPlayer OpenGL ES bridge for Media3 / ExoPlayer video.
//
// ExoPlayer decodes into an android.graphics.SurfaceTexture. That texture is
// an OpenGL ES "external" texture (GL_TEXTURE_EXTERNAL_OES), which Unity
// cannot sample directly. This plugin creates the external texture, the
// SurfaceTexture and the Surface on Unity's render thread (a SurfaceTexture
// must live on the thread whose EGL context owns the texture), then blits the
// newest frame into the Unity RenderTexture that the video screen samples.
//
// The blit is executed from C# with GL.IssuePluginEvent, so all GL calls run
// on the render thread with Unity's context current.

#include <jni.h>
#include <GLES3/gl3.h>
#include <GLES2/gl2ext.h>
#include <android/log.h>
#include <cstdio>
#include <cstring>

#define LOG_TAG "AmbientOes"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, LOG_TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, LOG_TAG, __VA_ARGS__)

// GLES3 has no core framebuffer sRGB write conversion, but some drivers
// expose it through GL_EXT_sRGB_write_control and Unity may toggle it.
// The native blit writes sRGB-encoded values, so that conversion must be
// off for this draw and restored afterwards.
#ifndef GL_FRAMEBUFFER_SRGB
#define GL_FRAMEBUFFER_SRGB 0x8DB9
#endif

namespace {

JavaVM* gVm = nullptr;
jclass gMediaClass = nullptr;
jobject gSurfaceTexture = nullptr;
jmethodID gUpdateTexImage = nullptr;
jmethodID gGetTransformMatrix = nullptr;

GLuint gOesTex = 0;
GLuint gProgram = 0;
GLuint gVao = 0;
GLuint gVbo = 0;
GLuint gFbo = 0;
GLint gUniformTex = -1;
GLint gUniformMatrix = -1;
GLint gUniformFlip = -1;
GLint gUniformColorMode = -1;

// 0 = SDR (already sRGB-encoded), 1 = HDR10/PQ (BT.2020), 2 = HLG (BT.2020).
// Set from C# once Media3 reports the stream's ColorInfo.
int gColorMode = 0;

int gDestTex = 0;
int gDestW = 0;
int gDestH = 0;

bool gProgramTried = false;
bool gSurfaceTried = false;
bool gSurfaceReady = false;
bool gSurfaceResetRequested = false;
bool gFlip = false;   // SurfaceTexture already hands back an upright matrix

JNIEnv* GetEnv()
{
    if (gVm == nullptr)
        return nullptr;

    JNIEnv* env = nullptr;

    if (gVm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) == JNI_OK)
        return env;

    if (gVm->AttachCurrentThread(&env, nullptr) != JNI_OK)
        return nullptr;

    return env;
}

GLuint Compile(GLenum type, const char* source)
{
    GLuint shader = glCreateShader(type);
    glShaderSource(shader, 1, &source, nullptr);
    glCompileShader(shader);

    GLint ok = 0;
    glGetShaderiv(shader, GL_COMPILE_STATUS, &ok);

    if (ok == GL_FALSE)
    {
        char log[1024];
        GLsizei length = 0;
        glGetShaderInfoLog(shader, sizeof(log) - 1, &length, log);
        log[length] = '\0';
        LOGE("shader compile failed: %s", log);
        glDeleteShader(shader);
        return 0;
    }

    return shader;
}

bool BuildProgram()
{
    if (gProgram != 0)
        return true;

    if (gProgramTried)
        return false;

    gProgramTried = true;

    static const char* kVertex =
        "#version 300 es\n"
        "layout(location = 0) in vec2 aPos;\n"
        "layout(location = 1) in vec2 aUv;\n"
        "uniform mat4 uMatrix;\n"
        "uniform float uFlip;\n"
        "out vec2 vUv;\n"
        "void main() {\n"
        "  vec2 uv = (uMatrix * vec4(aUv, 0.0, 1.0)).xy;\n"
        "  vUv = vec2(uv.x, mix(uv.y, 1.0 - uv.y, uFlip));\n"
        "  gl_Position = vec4(aPos, 0.0, 1.0);\n"
        "}\n";

    // The decoder hands us an sRGB-encoded frame for SDR and PQ/HLG
    // BT.2020 for HDR. The destination is an sRGB RenderTexture, so SDR
    // frames are copied verbatim (8-bit sRGB storage keeps shadow detail;
    // storing 8-bit linear crushed it and produced banding). HDR frames are
    // tone mapped to 8-bit sRGB here: PQ/HLG -> linear nits -> BT.709 ->
    // soft-knee SDR -> sRGB encode. The branch is uniform, so SDR playback
    // pays nothing for it.
    static const char* kFragment =
        "#version 300 es\n"
        "#extension GL_OES_EGL_image_external_essl3 : require\n"
        "precision highp float;\n"
        "in vec2 vUv;\n"
        "uniform samplerExternalOES uTex;\n"
        "uniform int uColorMode;\n"
        "out vec4 fragColor;\n"
        "vec3 PqToNits(vec3 e) {\n"
        "  const float m1 = 0.1593017578125;\n"
        "  const float m2 = 78.84375;\n"
        "  const float c1 = 0.8359375;\n"
        "  const float c2 = 18.8515625;\n"
        "  const float c3 = 18.6875;\n"
        "  vec3 p = pow(max(e, 0.0), vec3(1.0 / m2));\n"
        "  vec3 num = max(p - c1, 0.0);\n"
        "  vec3 den = max(c2 - c3 * p, 1e-6);\n"
        "  return 10000.0 * pow(num / den, vec3(1.0 / m1));\n"
        "}\n"
        "vec3 HlgToLinear(vec3 e) {\n"
        "  const float a = 0.17883277;\n"
        "  const float b = 0.28466892;\n"
        "  const float c = 0.55991073;\n"
        "  vec3 lo = e * e / 3.0;\n"
        "  vec3 hi = (exp((e - c) / a) + b) / 12.0;\n"
        "  return mix(lo, hi, step(vec3(0.5), e));\n"
        "}\n"
        "vec3 Bt2020To709(vec3 c) {\n"
        "  return vec3(\n"
        "    dot(c, vec3( 1.6605, -0.5876, -0.0728)),\n"
        "    dot(c, vec3(-0.1246,  1.1329, -0.0083)),\n"
        "    dot(c, vec3(-0.0182, -0.1186,  1.1368)));\n"
        "}\n"
        "vec3 LinearToSrgb(vec3 c) {\n"
        "  c = clamp(c, 0.0, 1.0);\n"
        "  vec3 lo = c * 12.92;\n"
        "  vec3 hi = 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055;\n"
        "  return mix(lo, hi, step(vec3(0.0031308), c));\n"
        "}\n"
        "vec3 HdrToSdr(vec3 c) {\n"
        "  vec3 lin;\n"
        "  if (uColorMode == 2) {\n"
        "    lin = HlgToLinear(c);\n"
        "    float y = dot(lin, vec3(0.2627, 0.6780, 0.0593));\n"
        "    lin = lin * (1000.0 / 203.0) * pow(max(y, 1e-5), 0.2);\n"
        "    lin = Bt2020To709(lin);\n"
        "  } else {\n"
        "    lin = Bt2020To709(PqToNits(c)) * (1.0 / 203.0);\n"
        "  }\n"
        "  lin = max(lin, 0.0);\n"
        "  vec3 knee = 0.75 + 0.25 * (1.0 - exp(-(lin - 0.75) / 0.25));\n"
        "  lin = mix(lin, knee, step(vec3(0.75), lin));\n"
        "  return LinearToSrgb(lin);\n"
        "}\n"
        // On Quest (and other Android targets) the external sampler applies a
        // BT.601 YUV->RGB matrix to BT.709 content when dataSpace is unknown;
        // rematrix into BT.709 RGB. C = M_BT709 * inverse(M_BT601); numerically
        // verified against a rendered frame. GLSL mat3 constructor takes columns.
        "const mat3 kBt709FromBt601 = mat3(\n"
        "   1.0864,  0.0966, -0.0141,\n"
        "  -0.0723,  0.8450, -0.0277,\n"
        "  -0.0141,  0.0584,  1.0418);\n"
        "void main() {\n"
        "  vec4 sampled = texture(uTex, vUv);\n"
        "  vec3 c = sampled.rgb;\n"
        "  if (uColorMode == 0) {\n"
        "    c = kBt709FromBt601 * c;\n"
        "  } else {\n"
        "    c = HdrToSdr(c);\n"
        "  }\n"
        // Preserve per-pixel source transparency when present; opaque
        // (YUV / SDR / HDR) sources report alpha=1. Consumers decide
        // whether to use it; nothing is keyed from colour.
        "  fragColor = vec4(c, clamp(sampled.a, 0.0, 1.0));\n"
        "}\n";

    GLuint vs = Compile(GL_VERTEX_SHADER, kVertex);
    GLuint fs = Compile(GL_FRAGMENT_SHADER, kFragment);

    if (vs == 0 || fs == 0)
    {
        if (vs) glDeleteShader(vs);
        if (fs) glDeleteShader(fs);
        return false;
    }

    gProgram = glCreateProgram();
    glAttachShader(gProgram, vs);
    glAttachShader(gProgram, fs);
    glLinkProgram(gProgram);

    GLint ok = 0;
    glGetProgramiv(gProgram, GL_LINK_STATUS, &ok);

    glDeleteShader(vs);
    glDeleteShader(fs);

    if (ok == GL_FALSE)
    {
        char log[1024];
        GLsizei length = 0;
        glGetProgramInfoLog(gProgram, sizeof(log) - 1, &length, log);
        log[length] = '\0';
        LOGE("program link failed: %s", log);
        glDeleteProgram(gProgram);
        gProgram = 0;
        return false;
    }

    gUniformTex = glGetUniformLocation(gProgram, "uTex");
    gUniformMatrix = glGetUniformLocation(gProgram, "uMatrix");
    gUniformFlip = glGetUniformLocation(gProgram, "uFlip");
    gUniformColorMode = glGetUniformLocation(gProgram, "uColorMode");

    static const GLfloat kQuad[] = {
        -1.0f, -1.0f, 0.0f, 0.0f,
         1.0f, -1.0f, 1.0f, 0.0f,
        -1.0f,  1.0f, 0.0f, 1.0f,
         1.0f,  1.0f, 1.0f, 1.0f
    };

    glGenVertexArrays(1, &gVao);
    glBindVertexArray(gVao);

    glGenBuffers(1, &gVbo);
    glBindBuffer(GL_ARRAY_BUFFER, gVbo);
    glBufferData(GL_ARRAY_BUFFER, sizeof(kQuad), kQuad, GL_STATIC_DRAW);

    glEnableVertexAttribArray(0);
    glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, 4 * sizeof(GLfloat),
                          reinterpret_cast<void*>(0));

    glEnableVertexAttribArray(1);
    glVertexAttribPointer(1, 2, GL_FLOAT, GL_FALSE, 4 * sizeof(GLfloat),
                          reinterpret_cast<void*>(2 * sizeof(GLfloat)));

    glBindVertexArray(0);

    LOGI("program ready");

    return true;
}

void CreateSurfaceTexture()
{
    if (gSurfaceTried)
        return;

    gSurfaceTried = true;

    if (gVm == nullptr || gMediaClass == nullptr)
    {
        gSurfaceTried = false;
        return;
    }

    JNIEnv* env = GetEnv();

    if (env == nullptr)
    {
        gSurfaceTried = false;
        return;
    }

    if (gOesTex == 0)
    {
        glGenTextures(1, &gOesTex);
        glBindTexture(GL_TEXTURE_EXTERNAL_OES, gOesTex);
        glTexParameteri(GL_TEXTURE_EXTERNAL_OES, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_EXTERNAL_OES, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_EXTERNAL_OES, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_EXTERNAL_OES, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
        glBindTexture(GL_TEXTURE_EXTERNAL_OES, 0);
    }

    jclass stClass = env->FindClass("android/graphics/SurfaceTexture");

    if (stClass == nullptr)
    {
        LOGE("SurfaceTexture class not found");
        env->ExceptionClear();
        gSurfaceTried = false;
        return;
    }

    jmethodID stCtor = env->GetMethodID(stClass, "<init>", "(I)V");

    if (stCtor == nullptr)
    {
        LOGE("SurfaceTexture ctor not found");
        env->ExceptionClear();
        env->DeleteLocalRef(stClass);
        gSurfaceTried = false;
        return;
    }

    jobject st = env->NewObject(stClass, stCtor, static_cast<jint>(gOesTex));

    if (env->ExceptionCheck() || st == nullptr)
    {
        LOGE("SurfaceTexture creation failed");
        env->ExceptionClear();
        env->DeleteLocalRef(stClass);
        gSurfaceTried = false;
        return;
    }

    gSurfaceTexture = env->NewGlobalRef(st);

    env->DeleteLocalRef(stClass);
    env->DeleteLocalRef(st);

    gUpdateTexImage = env->GetMethodID(
        env->GetObjectClass(gSurfaceTexture), "updateTexImage", "()V");
    gGetTransformMatrix = env->GetMethodID(
        env->GetObjectClass(gSurfaceTexture), "getTransformMatrix", "([F)V");

    jclass surfaceClass = env->FindClass("android/view/Surface");

    if (surfaceClass == nullptr)
    {
        LOGE("Surface class not found");
        env->ExceptionClear();
        gSurfaceTried = false;
        return;
    }

    jmethodID surfaceCtor = env->GetMethodID(
        surfaceClass, "<init>", "(Landroid/graphics/SurfaceTexture;)V");

    jobject surface = nullptr;

    if (surfaceCtor != nullptr)
        surface = env->NewObject(surfaceClass, surfaceCtor, gSurfaceTexture);

    env->DeleteLocalRef(surfaceClass);

    if (surface == nullptr)
    {
        LOGE("Surface creation failed");
        env->ExceptionClear();
        gSurfaceTried = false;
        return;
    }

    jmethodID onCreated = env->GetStaticMethodID(
        gMediaClass, "onSurfaceCreated", "(Landroid/view/Surface;)V");

    if (onCreated == nullptr)
    {
        LOGE("AmbientMediaVideo.onSurfaceCreated not found");
        env->ExceptionClear();
        env->DeleteLocalRef(surface);
        gSurfaceTried = false;
        return;
    }

    env->CallStaticVoidMethod(gMediaClass, onCreated, surface);

    if (env->ExceptionCheck())
    {
        LOGE("onSurfaceCreated threw");
        env->ExceptionClear();
        env->DeleteLocalRef(surface);
        gSurfaceTried = false;
        return;
    }

    env->DeleteLocalRef(surface);

    gSurfaceReady = true;

    LOGI("surface ready (oes tex %u)", gOesTex);
}

// NextLib's software video decoder (VC-1/WMV) draws through
// ANativeWindow_lock(), which calls Surface::connect(NATIVE_WINDOW_API_CPU)
// on the shared Surface and never disconnects it. A later hardware MediaCodec
// renderer then cannot connect the same Surface (API_MEDIA) and fails with
// "Cannot play". Replacing the SurfaceTexture and Surface gives every new
// playback a clean Surface; must run on the GL thread.
void ResetSurfaceTexture()
{
    if (gSurfaceTexture != nullptr)
    {
        JNIEnv* env = GetEnv();

        if (env != nullptr)
        {
            jclass stClass = env->GetObjectClass(gSurfaceTexture);

            if (stClass != nullptr)
            {
                jmethodID release = env->GetMethodID(stClass, "release", "()V");

                if (release != nullptr)
                    env->CallVoidMethod(gSurfaceTexture, release);

                env->ExceptionClear();
                env->DeleteLocalRef(stClass);
            }

            env->DeleteGlobalRef(gSurfaceTexture);
        }

        gSurfaceTexture = nullptr;
    }

    gUpdateTexImage = nullptr;
    gGetTransformMatrix = nullptr;
    gSurfaceTried = false;
    gSurfaceReady = false;

    if (gOesTex != 0)
    {
        glDeleteTextures(1, &gOesTex);
        gOesTex = 0;
    }

    CreateSurfaceTexture();
    LOGI("surface reset (oes tex %u)", gOesTex);
}

bool HasSrgbWriteControl()
{
    static int cached = -1;

    if (cached < 0)
    {
        const char* ext = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
        cached = (ext != nullptr &&
                  (strstr(ext, "GL_EXT_sRGB_write_control") != nullptr ||
                   strstr(ext, "GL_ARB_framebuffer_sRGB") != nullptr)) ? 1 : 0;
    }

    return cached == 1;
}

void BlitEvent(int /*eventId*/)
{
    // The EGL context can be recreated (that is what happens when Android
    // pauses the activity), which silently invalidates every GL object this
    // plugin owns. The Java Surface and the ExoPlayer surface are re-created
    // from scratch in that case, so video recovers instead of freezing.
    if (gOesTex != 0 && glIsTexture(gOesTex) == GL_FALSE)
    {
        LOGI("GL context changed, rebuilding video bridge");
        gOesTex = 0;
        gProgram = 0;
        gProgramTried = false;
        gVao = 0;
        gVbo = 0;
        gFbo = 0;
        gSurfaceReady = false;

        if (gSurfaceTexture != nullptr)
        {
            JNIEnv* env = GetEnv();
            if (env != nullptr)
                env->DeleteGlobalRef(gSurfaceTexture);
        }

        gSurfaceTexture = nullptr;
        gUpdateTexImage = nullptr;
        gGetTransformMatrix = nullptr;
        gSurfaceTried = false;
    }

    if (!BuildProgram())
        return;

    if (gSurfaceResetRequested)
    {
        gSurfaceResetRequested = false;
        ResetSurfaceTexture();
    }

    CreateSurfaceTexture();

    if (gSurfaceTexture == nullptr || gUpdateTexImage == nullptr)
        return;

    JNIEnv* env = GetEnv();

    if (env == nullptr)
        return;

    env->CallVoidMethod(gSurfaceTexture, gUpdateTexImage);

    if (env->ExceptionCheck())
    {
        env->ExceptionClear();
        return;
    }

    if (gDestTex == 0 || gDestW <= 0 || gDestH <= 0)
        return;

    jfloatArray matrixArray = env->NewFloatArray(16);

    if (matrixArray == nullptr)
        return;

    env->CallVoidMethod(gSurfaceTexture, gGetTransformMatrix, matrixArray);

    jfloat matrix[16];

    if (env->ExceptionCheck())
    {
        env->ExceptionClear();
        env->DeleteLocalRef(matrixArray);
        return;
    }

    env->GetFloatArrayRegion(matrixArray, 0, 16, matrix);
    env->DeleteLocalRef(matrixArray);

    GLint previousFbo = 0;
    GLint previousViewport[4] = { 0, 0, 0, 0 };
    GLint previousProgram = 0;
    GLint previousVao = 0;
    GLint previousActive = GL_TEXTURE0;
    GLboolean blend = glIsEnabled(GL_BLEND);
    GLboolean depth = glIsEnabled(GL_DEPTH_TEST);
    GLboolean cull = glIsEnabled(GL_CULL_FACE);
    const bool canSrgbWrite = HasSrgbWriteControl();
    GLboolean srgbWrite = canSrgbWrite ? glIsEnabled(GL_FRAMEBUFFER_SRGB) : GL_FALSE;

    glGetIntegerv(GL_FRAMEBUFFER_BINDING, &previousFbo);
    glGetIntegerv(GL_VIEWPORT, previousViewport);
    glGetIntegerv(GL_CURRENT_PROGRAM, &previousProgram);
    glGetIntegerv(GL_VERTEX_ARRAY_BINDING, &previousVao);
    glGetIntegerv(GL_ACTIVE_TEXTURE, &previousActive);

    glDisable(GL_BLEND);
    glDisable(GL_DEPTH_TEST);
    glDisable(GL_CULL_FACE);
    // The destination is an sRGB texture and the shader already emits
    // sRGB-encoded values. OpenGL ES 3 does not apply framebuffer sRGB
    // encoding unless GL_EXT_sRGB_write_control is explicitly enabled, so
    // disable it around the draw if the driver exposes it.
    if (canSrgbWrite)
        glDisable(GL_FRAMEBUFFER_SRGB);

    if (gFbo == 0)
        glGenFramebuffers(1, &gFbo);

    glBindFramebuffer(GL_FRAMEBUFFER, gFbo);
    glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0,
                           GL_TEXTURE_2D, static_cast<GLuint>(gDestTex), 0);
    if (glCheckFramebufferStatus(GL_FRAMEBUFFER) == GL_FRAMEBUFFER_COMPLETE)
    {
        glViewport(0, 0, gDestW, gDestH);
        glUseProgram(gProgram);
        glBindVertexArray(gVao);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_EXTERNAL_OES, gOesTex);

        if (gUniformTex >= 0)
            glUniform1i(gUniformTex, 0);

        if (gUniformMatrix >= 0)
            glUniformMatrix4fv(gUniformMatrix, 1, GL_FALSE, matrix);

        if (gUniformFlip >= 0)
            glUniform1f(gUniformFlip, gFlip ? 1.0f : 0.0f);

        if (gUniformColorMode >= 0)
            glUniform1i(gUniformColorMode, gColorMode);

        glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
    }
    else
    {
        LOGE("destination framebuffer incomplete");
    }

    glBindTexture(GL_TEXTURE_EXTERNAL_OES, 0);
    glBindVertexArray(previousVao);
    glBindFramebuffer(GL_FRAMEBUFFER, previousFbo);
    glViewport(previousViewport[0], previousViewport[1],
               previousViewport[2], previousViewport[3]);
    glUseProgram(previousProgram);
    glActiveTexture(previousActive);

    if (blend) glEnable(GL_BLEND);
    if (depth) glEnable(GL_DEPTH_TEST);
    if (cull) glEnable(GL_CULL_FACE);
    if (srgbWrite) glEnable(GL_FRAMEBUFFER_SRGB);
}

} // namespace

extern "C" {

JNIEXPORT void JNICALL
AmbientOes_Init(jlong javaVm, jlong mediaClass)
{
    gVm = reinterpret_cast<JavaVM*>(javaVm);

    JNIEnv* env = GetEnv();
    if (env != nullptr && mediaClass != 0) {
        gMediaClass = reinterpret_cast<jclass>(
            env->NewGlobalRef(reinterpret_cast<jobject>(mediaClass)));
    }

    LOGI("native init vm=%p class=%p", gVm, gMediaClass);
}

JNIEXPORT void JNICALL
AmbientOes_SetDestination(jint texture, jint width, jint height)
{
    gDestTex = texture;
    gDestW = width;
    gDestH = height;
    LOGI("destination %dx%d tex %d", width, height, texture);
}

JNIEXPORT void JNICALL
AmbientOes_SetFlip(jboolean flip)
{
    gFlip = flip == JNI_TRUE;
}

JNIEXPORT void JNICALL
AmbientOes_SetColor(jint mode)
{
    if (mode < 0 || mode > 2)
        mode = 0;

    if (gColorMode != mode)
        LOGI("color mode %d", mode);

    gColorMode = mode;
}

JNIEXPORT jboolean JNICALL
AmbientOes_HasSurface()
{
    return gSurfaceReady ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT void JNICALL
AmbientOes_RequestSurfaceReset()
{
    gSurfaceResetRequested = true;
}

JNIEXPORT jlong JNICALL
AmbientOes_BlitPointer()
{
    return reinterpret_cast<jlong>(&BlitEvent);
}

} // extern "C"
