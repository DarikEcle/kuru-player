// KuruPlayer MVC (H.264 Multi-view Coding / Blu-ray 3D) video pipeline.
//
// The decoder itself is altc264 (third_party/altc264, MIT, linked as
// libaltc264.so). Java demuxers (AmbientMvcPlayer) feed access units as
// Annex-B with timestamps; this plugin converts the packed stereo YUV frame
// returned by altc264 to 8-bit planes, queues it and renders it into the
// Unity destination RenderTexture on the GL render thread (triggered by
// GL.IssuePluginEvent from MediaVideoBridge.Tick()).

#include <jni.h>
#include <GLES3/gl3.h>
#include <GLES2/gl2ext.h>
#include <android/log.h>

#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "altc264.h"

#define LOG_TAG "AmbientMvc"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, LOG_TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, LOG_TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, LOG_TAG, __VA_ARGS__)

#ifndef GL_FRAMEBUFFER_SRGB
#define GL_FRAMEBUFFER_SRGB 0x8DB9
#endif

namespace {

struct DecodedFrame {
    int width = 0;
    int height = 0;
    int chromaWidth = 0;
    int chromaHeight = 0;
    std::vector<uint8_t> y;
    std::vector<uint8_t> cb;
    std::vector<uint8_t> cr;
    int64_t ptsUs = 0;
    uint64_t serial = 0;
};

std::mutex gDecMutex;
Altc264Decoder* gDec = nullptr;
int64_t gLastQueuedPtsUs = -1;
std::string gVersion;

std::mutex gFrameMutex;
std::deque<std::shared_ptr<DecodedFrame>> gQueue;
std::shared_ptr<DecodedFrame> gDisplay;
uint64_t gSerialCounter = 0;

std::atomic<uint64_t> gFrameCount{0};
std::atomic<uint64_t> gShownCount{0};
std::atomic<uint64_t> gBlitSkipped{0};
std::atomic<uint64_t> gBlitCalls{0};
std::atomic<int> gWidth{0};
std::atomic<int> gHeight{0};
std::atomic<int64_t> gClockUs{0};
std::atomic<bool> gPlaying{false};
std::atomic<float> gSpeed{1.0f};

// GL side (only touched on the Unity render thread inside BlitEvent).
std::atomic<int> gDestTex{0};
std::atomic<int> gDestW{0};
std::atomic<int> gDestH{0};
GLuint gProgram = 0;
GLuint gVao = 0;
GLuint gVbo = 0;
GLuint gFbo = 0;
GLuint gTexY = 0;
GLuint gTexCb = 0;
GLuint gTexCr = 0;
int gTexW = 0;
int gTexH = 0;
int gTexCW = 0;
int gTexCH = 0;
uint64_t gUploadedSerial = 0;

void copyPlane(const uint8_t* src, int srcStride, int bitDepth, uint8_t* dst,
               int width, int height) {
    if (src == nullptr || dst == nullptr || width <= 0 || height <= 0)
        return;
    if (bitDepth <= 8) {
        size_t row = static_cast<size_t>(width);
        for (int y = 0; y < height; y++)
            std::memcpy(dst + row * y, src + static_cast<size_t>(srcStride) * y, row);
        return;
    }
    int shift = bitDepth - 8;
    if (shift < 0) shift = 0;
    for (int y = 0; y < height; y++) {
        const uint16_t* s = reinterpret_cast<const uint16_t*>(src + static_cast<size_t>(srcStride) * y);
        uint8_t* d = dst + static_cast<size_t>(width) * y;
        for (int x = 0; x < width; x++)
            d[x] = static_cast<uint8_t>(s[x] >> shift);
    }
}

std::shared_ptr<DecodedFrame> convertPicture(const Altc264Picture& pic) {
    if (pic.width <= 0 || pic.height <= 0 || pic.data[0] == nullptr)
        return nullptr;
    auto f = std::make_shared<DecodedFrame>();
    f->width = pic.width;
    f->height = pic.height;
    f->chromaWidth = pic.chroma_width > 0 ? pic.chroma_width : ((pic.width + 1) / 2);
    f->chromaHeight = pic.chroma_height > 0 ? pic.chroma_height : ((pic.height + 1) / 2);
    if (pic.bit_depth_luma <= 0 || pic.bit_depth_luma > 14 ||
        pic.bit_depth_chroma <= 0 || pic.bit_depth_chroma > 14) {
        LOGE("unsupported bit depth luma=%d chroma=%d", pic.bit_depth_luma, pic.bit_depth_chroma);
        return nullptr;
    }
    f->y.resize(static_cast<size_t>(f->width) * static_cast<size_t>(f->height));
    copyPlane(pic.data[0], static_cast<int>(pic.stride[0]), pic.bit_depth_luma,
              f->y.data(), f->width, f->height);
    bool hasChroma = pic.data[1] != nullptr && pic.data[2] != nullptr &&
                     f->chromaWidth > 0 && f->chromaHeight > 0;
    if (hasChroma) {
        f->cb.resize(static_cast<size_t>(f->chromaWidth) * static_cast<size_t>(f->chromaHeight));
        f->cr.resize(static_cast<size_t>(f->chromaWidth) * static_cast<size_t>(f->chromaHeight));
        copyPlane(pic.data[1], static_cast<int>(pic.stride[1]), pic.bit_depth_chroma,
                  f->cb.data(), f->chromaWidth, f->chromaHeight);
        copyPlane(pic.data[2], static_cast<int>(pic.stride[2]), pic.bit_depth_chroma,
                  f->cr.data(), f->chromaWidth, f->chromaHeight);
    } else {
        f->chromaWidth = 0;
        f->chromaHeight = 0;
    }
    f->ptsUs = pic.has_pts ? static_cast<int64_t>(pic.pts) : 0;
    f->serial = ++gSerialCounter;
    return f;
}

// Must be called with gDecMutex held.
void drainPicturesLocked() {
    if (gDec == nullptr)
        return;
    for (;;) {
        Altc264Picture pic;
        std::memset(&pic, 0, sizeof(pic));
        int rc = altc264_get_picture(gDec, &pic);
        if (rc != ALTC264_OK)
            break;
        auto frame = convertPicture(pic);
        altc264_picture_unref(&pic);
        if (!frame)
            continue;
        if (frame->serial <= 16) {
            LOGI("decoded frame %llu pts=%lldus %dx%d",
                 static_cast<unsigned long long>(frame->serial),
                 static_cast<long long>(frame->ptsUs), frame->width, frame->height);
        }
        if (gLastQueuedPtsUs >= 0 && frame->ptsUs + 20000 < gLastQueuedPtsUs) {
            static std::atomic<int> warnCount{0};
            if (warnCount.fetch_add(1) < 4) {
                LOGW("non-monotonic output pts=%lldus after %lldus",
                     static_cast<long long>(frame->ptsUs),
                     static_cast<long long>(gLastQueuedPtsUs));
            }
        }
        gLastQueuedPtsUs = frame->ptsUs;
        gFrameCount.fetch_add(1, std::memory_order_relaxed);
        if (gWidth.load(std::memory_order_relaxed) != frame->width ||
            gHeight.load(std::memory_order_relaxed) != frame->height) {
            gWidth.store(frame->width, std::memory_order_relaxed);
            gHeight.store(frame->height, std::memory_order_relaxed);
            LOGI("frame size %dx%d (serial %llu)", frame->width, frame->height,
                 static_cast<unsigned long long>(frame->serial));
        }
        {
            std::lock_guard<std::mutex> lk(gFrameMutex);
            // Keep memory bounded even if the Java worker gets ahead.
            while (gQueue.size() >= 48)
                gQueue.pop_front();
            gQueue.push_back(std::move(frame));
        }
    }
}

// ---------------------------------------------------------------------------
// GLES rendering
// ---------------------------------------------------------------------------

GLuint compileShader(GLenum type, const char* source) {
    GLuint sh = glCreateShader(type);
    glShaderSource(sh, 1, &source, nullptr);
    glCompileShader(sh);
    GLint ok = 0;
    glGetShaderiv(sh, GL_COMPILE_STATUS, &ok);
    if (ok == GL_FALSE) {
        char log[1024];
        GLsizei len = 0;
        glGetShaderInfoLog(sh, sizeof(log) - 1, &len, log);
        log[len] = 0;
        LOGE("shader compile failed: %s", log);
        glDeleteShader(sh);
        return 0;
    }
    return sh;
}

bool buildProgram() {
    if (gProgram != 0 && glIsProgram(gProgram))
        return true;
    gProgram = 0;
    static const char* kVertex =
        "#version 300 es\n"
        "layout(location = 0) in vec2 aPos;\n"
        "layout(location = 1) in vec2 aUv;\n"
        "out vec2 vUv;\n"
        "void main() {\n"
        "  // Decoder rows are top-to-bottom; GL textures put row 0 at v=0.\n"
        "  vUv = vec2(aUv.x, 1.0 - aUv.y);\n"
        "  gl_Position = vec4(aPos, 0.0, 1.0);\n"
        "}\n";
    static const char* kFragment =
        "#version 300 es\n"
        "precision highp float;\n"
        "in vec2 vUv;\n"
        "uniform sampler2D uTexY;\n"
        "uniform sampler2D uTexCb;\n"
        "uniform sampler2D uTexCr;\n"
        "out vec4 fragColor;\n"
        "void main() {\n"
        "  float y = (texture(uTexY, vUv).r - 16.0 / 255.0) * (255.0 / 219.0);\n"
        "  float cb = (texture(uTexCb, vUv).r - 128.0 / 255.0) * (255.0 / 224.0);\n"
        "  float cr = (texture(uTexCr, vUv).r - 128.0 / 255.0) * (255.0 / 224.0);\n"
        "  vec3 rgb = vec3(y + 1.5748 * cr,\n"
        "                  y - 0.1873 * cb - 0.4681 * cr,\n"
        "                  y + 1.8556 * cb);\n"
        "  fragColor = vec4(clamp(rgb, 0.0, 1.0), 1.0);\n"
        "}\n";
    GLuint vs = compileShader(GL_VERTEX_SHADER, kVertex);
    GLuint fs = compileShader(GL_FRAGMENT_SHADER, kFragment);
    if (vs == 0 || fs == 0) {
        if (vs) glDeleteShader(vs);
        if (fs) glDeleteShader(fs);
        return false;
    }
    GLuint prog = glCreateProgram();
    glAttachShader(prog, vs);
    glAttachShader(prog, fs);
    glBindAttribLocation(prog, 0, "aPos");
    glBindAttribLocation(prog, 1, "aUv");
    glLinkProgram(prog);
    GLint ok = 0;
    glGetProgramiv(prog, GL_LINK_STATUS, &ok);
    glDeleteShader(vs);
    glDeleteShader(fs);
    if (ok == GL_FALSE) {
        char log[1024];
        GLsizei len = 0;
        glGetProgramInfoLog(prog, sizeof(log) - 1, &len, log);
        log[len] = 0;
        LOGE("program link failed: %s", log);
        glDeleteProgram(prog);
        return false;
    }
    gProgram = prog;
    glUseProgram(gProgram);
    glUniform1i(glGetUniformLocation(gProgram, "uTexY"), 0);
    glUniform1i(glGetUniformLocation(gProgram, "uTexCb"), 1);
    glUniform1i(glGetUniformLocation(gProgram, "uTexCr"), 2);
    glUseProgram(0);
    LOGI("GL program ready");
    return true;
}

void ensureQuad() {
    if (gVao != 0 && glIsVertexArray(gVao))
        return;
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
}

bool hasSrgbWriteControl() {
    static int cached = -1;
    if (cached < 0) {
        const char* ext = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
        cached = (ext != nullptr &&
                  (std::strstr(ext, "GL_EXT_sRGB_write_control") != nullptr ||
                   std::strstr(ext, "GL_ARB_framebuffer_sRGB") != nullptr)) ? 1 : 0;
    }
    return cached == 1;
}

void uploadTextures(const DecodedFrame& f) {
    bool recreate = gTexY == 0 || gTexCb == 0 || gTexCr == 0 ||
                    !glIsTexture(gTexY) || !glIsTexture(gTexCb) || !glIsTexture(gTexCr);
    if (recreate) {
        if (gTexY && glIsTexture(gTexY)) glDeleteTextures(1, &gTexY);
        if (gTexCb && glIsTexture(gTexCb)) glDeleteTextures(1, &gTexCb);
        if (gTexCr && glIsTexture(gTexCr)) glDeleteTextures(1, &gTexCr);
        glGenTextures(1, &gTexY);
        glGenTextures(1, &gTexCb);
        glGenTextures(1, &gTexCr);
        gTexW = gTexH = gTexCW = gTexCH = 0;
    }
    GLuint tex[3] = {gTexY, gTexCb, gTexCr};
    for (int i = 0; i < 3; i++) {
        glActiveTexture(GL_TEXTURE0 + i);
        glBindTexture(GL_TEXTURE_2D, tex[i]);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
    }
    glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
    bool sizeChanged = recreate || gTexW != f.width || gTexH != f.height ||
                       gTexCW != f.chromaWidth || gTexCH != f.chromaHeight;
    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, gTexY);
    glActiveTexture(GL_TEXTURE1);
    glBindTexture(GL_TEXTURE_2D, gTexCb);
    glActiveTexture(GL_TEXTURE2);
    glBindTexture(GL_TEXTURE_2D, gTexCr);
    if (sizeChanged || f.chromaWidth <= 0 || f.chromaHeight <= 0) {
        glActiveTexture(GL_TEXTURE0);
        glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, f.width, f.height, 0, GL_RED, GL_UNSIGNED_BYTE,
                     f.y.data());
        if (f.chromaWidth > 0 && f.chromaHeight > 0) {
            glActiveTexture(GL_TEXTURE1);
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, f.chromaWidth, f.chromaHeight, 0, GL_RED,
                         GL_UNSIGNED_BYTE, f.cb.data());
            glActiveTexture(GL_TEXTURE2);
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, f.chromaWidth, f.chromaHeight, 0, GL_RED,
                         GL_UNSIGNED_BYTE, f.cr.data());
        } else {
            // Monochrome: 1x1 mid-grey chroma textures.
            uint8_t grey = 128;
            glActiveTexture(GL_TEXTURE1);
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, 1, 1, 0, GL_RED, GL_UNSIGNED_BYTE, &grey);
            glActiveTexture(GL_TEXTURE2);
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, 1, 1, 0, GL_RED, GL_UNSIGNED_BYTE, &grey);
        }
        gTexW = f.width;
        gTexH = f.height;
        gTexCW = f.chromaWidth;
        gTexCH = f.chromaHeight;
    } else {
        glActiveTexture(GL_TEXTURE0);
        glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, f.width, f.height, GL_RED, GL_UNSIGNED_BYTE,
                        f.y.data());
        glActiveTexture(GL_TEXTURE1);
        glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, f.chromaWidth, f.chromaHeight, GL_RED,
                        GL_UNSIGNED_BYTE, f.cb.data());
        glActiveTexture(GL_TEXTURE2);
        glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, f.chromaWidth, f.chromaHeight, GL_RED,
                        GL_UNSIGNED_BYTE, f.cr.data());
    }
    glActiveTexture(GL_TEXTURE0);
}

void BlitEvent(int /*eventId*/) {
    int destTex = gDestTex.load(std::memory_order_relaxed);
    int destW = gDestW.load(std::memory_order_relaxed);
    int destH = gDestH.load(std::memory_order_relaxed);
    if (destTex == 0 || destW <= 0 || destH <= 0)
        return;
    gBlitCalls.fetch_add(1, std::memory_order_relaxed);

    std::shared_ptr<DecodedFrame> frame;
    int popped = 0;
    {
        std::lock_guard<std::mutex> lk(gFrameMutex);
        int64_t clock = gClockUs.load(std::memory_order_relaxed);
        while (!gQueue.empty() && gQueue.front()->ptsUs <= clock + 1000) {
            gDisplay = gQueue.front();
            gQueue.pop_front();
            popped++;
        }
        if (!gDisplay && !gQueue.empty() && clock <= gQueue.front()->ptsUs + 150000) {
            // Show the first frame as soon as it exists instead of waiting for
            // a clock tick that may sit just below its timestamp.
            gDisplay = gQueue.front();
            gQueue.pop_front();
            popped++;
        }
        frame = gDisplay;
    }
    if (!frame)
        return;
    if (!buildProgram())
        return;
    ensureQuad();
    if (gVao == 0)
        return;
    if (gTexY == 0 || !glIsTexture(gTexY))
        gUploadedSerial = 0;

    GLint previousFbo = 0;
    GLint previousViewport[4] = {0, 0, 0, 0};
    GLint previousProgram = 0;
    GLint previousVao = 0;
    GLint previousActive = GL_TEXTURE0;
    GLboolean blend = glIsEnabled(GL_BLEND);
    GLboolean depth = glIsEnabled(GL_DEPTH_TEST);
    GLboolean cull = glIsEnabled(GL_CULL_FACE);
    const bool canSrgbWrite = hasSrgbWriteControl();
    GLboolean srgbWrite = canSrgbWrite ? glIsEnabled(GL_FRAMEBUFFER_SRGB) : GL_FALSE;
    glGetIntegerv(GL_FRAMEBUFFER_BINDING, &previousFbo);
    glGetIntegerv(GL_VIEWPORT, previousViewport);
    glGetIntegerv(GL_CURRENT_PROGRAM, &previousProgram);
    glGetIntegerv(GL_VERTEX_ARRAY_BINDING, &previousVao);
    glGetIntegerv(GL_ACTIVE_TEXTURE, &previousActive);

    glDisable(GL_BLEND);
    glDisable(GL_DEPTH_TEST);
    glDisable(GL_CULL_FACE);
    if (canSrgbWrite)
        glDisable(GL_FRAMEBUFFER_SRGB);

    if (gFbo == 0 || !glIsFramebuffer(gFbo))
        glGenFramebuffers(1, &gFbo);
    glBindFramebuffer(GL_FRAMEBUFFER, gFbo);
    glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D,
                           static_cast<GLuint>(destTex), 0);
    if (glCheckFramebufferStatus(GL_FRAMEBUFFER) == GL_FRAMEBUFFER_COMPLETE) {
        glViewport(0, 0, destW, destH);
        bool uploaded = false;
        if (gUploadedSerial != frame->serial) {
            uploadTextures(*frame);
            gUploadedSerial = frame->serial;
            uploaded = true;
        }
        glUseProgram(gProgram);
        glBindVertexArray(gVao);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, gTexY);
        glActiveTexture(GL_TEXTURE1);
        glBindTexture(GL_TEXTURE_2D, gTexCb);
        glActiveTexture(GL_TEXTURE2);
        glBindTexture(GL_TEXTURE_2D, gTexCr);
        glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
        if (uploaded) {
            gShownCount.fetch_add(1, std::memory_order_relaxed);
            if (popped > 1)
                gBlitSkipped.fetch_add(static_cast<uint64_t>(popped - 1),
                                       std::memory_order_relaxed);
        } else if (popped > 1) {
            gBlitSkipped.fetch_add(static_cast<uint64_t>(popped),
                                   std::memory_order_relaxed);
        }
    } else {
        LOGE("destination framebuffer incomplete");
    }
    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, 0);
    glActiveTexture(GL_TEXTURE1);
    glBindTexture(GL_TEXTURE_2D, 0);
    glActiveTexture(GL_TEXTURE2);
    glBindTexture(GL_TEXTURE_2D, 0);
    glBindVertexArray(previousVao);
    glBindFramebuffer(GL_FRAMEBUFFER, previousFbo);
    glViewport(previousViewport[0], previousViewport[1], previousViewport[2], previousViewport[3]);
    glUseProgram(previousProgram);
    glActiveTexture(previousActive);
    if (blend) glEnable(GL_BLEND);
    if (depth) glEnable(GL_DEPTH_TEST);
    if (cull) glEnable(GL_CULL_FACE);
    if (srgbWrite) glEnable(GL_FRAMEBUFFER_SRGB);
}

} // namespace

// ---------------------------------------------------------------------------
// Unity/C# entry points (DllImport("ambient_mvc"))
// ---------------------------------------------------------------------------

extern "C" {

void AmbientMvc_SetDestination(int texture, int width, int height) {
    gDestTex.store(texture, std::memory_order_relaxed);
    gDestW.store(width, std::memory_order_relaxed);
    gDestH.store(height, std::memory_order_relaxed);
    LOGI("destination %dx%d tex %d", width, height, texture);
}

void* AmbientMvc_BlitPointer() {
    return reinterpret_cast<void*>(&BlitEvent);
}

// ---------------------------------------------------------------------------
// JNI entry points for AmbientMvcPlayer
// ---------------------------------------------------------------------------

JNIEXPORT jboolean JNICALL
Java_AmbientMvcPlayer_nativeOpen(JNIEnv* env, jclass, jint threads) {
    std::lock_guard<std::mutex> lk(gDecMutex);
    if (gDec != nullptr)
        altc264_close(&gDec);
    Altc264Settings settings;
    altc264_default_settings(&settings);
    int n = static_cast<int>(threads);
    if (n < 1)
        n = 1;
    if (n > 8)
        n = 8;
    settings.threads = n;
    settings.all_views = 1;
    settings.stereo_layout = ALTC264_STEREO_SIDE_BY_SIDE;
    settings.base_view_right = 0;
    int rc = altc264_open(&gDec, &settings);
    if (rc != ALTC264_OK || gDec == nullptr) {
        LOGE("altc264_open failed rc=%d", rc);
        return JNI_FALSE;
    }
    const char* version = altc264_version();
    gVersion = version != nullptr ? version : "";
    {
        std::lock_guard<std::mutex> fl(gFrameMutex);
        gQueue.clear();
        gDisplay.reset();
    }
    gFrameCount.store(0, std::memory_order_relaxed);
    gShownCount.store(0, std::memory_order_relaxed);
    gBlitSkipped.store(0, std::memory_order_relaxed);
    gBlitCalls.store(0, std::memory_order_relaxed);
    gLastQueuedPtsUs = -1;
    gWidth.store(0, std::memory_order_relaxed);
    gHeight.store(0, std::memory_order_relaxed);
    gClockUs.store(0, std::memory_order_relaxed);
    gPlaying.store(false, std::memory_order_relaxed);
    gSpeed.store(1.0f, std::memory_order_relaxed);
    LOGI("altc264 opened version=%s threads=%d", gVersion.c_str(), n);
    return JNI_TRUE;
}

JNIEXPORT void JNICALL
Java_AmbientMvcPlayer_nativeClose(JNIEnv*, jclass) {
    {
        std::lock_guard<std::mutex> lk(gDecMutex);
        if (gDec != nullptr) {
            altc264_close(&gDec);
            LOGI("altc264 closed");
        }
    }
    {
        std::lock_guard<std::mutex> fl(gFrameMutex);
        gQueue.clear();
        gDisplay.reset();
    }
    gWidth.store(0, std::memory_order_relaxed);
    gHeight.store(0, std::memory_order_relaxed);
}

JNIEXPORT void JNICALL
Java_AmbientMvcPlayer_nativeReset(JNIEnv*, jclass) {
    std::lock_guard<std::mutex> lk(gDecMutex);
    if (gDec != nullptr)
        altc264_reset(gDec);
    gLastQueuedPtsUs = -1;
    std::lock_guard<std::mutex> fl(gFrameMutex);
    gQueue.clear();
}

JNIEXPORT void JNICALL
Java_AmbientMvcPlayer_nativeSetExtradata(JNIEnv* env, jclass, jbyteArray data) {
    if (data == nullptr)
        return;
    jsize len = env->GetArrayLength(data);
    if (len <= 0)
        return;
    jbyte* bytes = env->GetByteArrayElements(data, nullptr);
    if (bytes == nullptr)
        return;
    std::lock_guard<std::mutex> lk(gDecMutex);
    if (gDec != nullptr) {
        int rc = altc264_set_extradata(gDec, reinterpret_cast<const uint8_t*>(bytes),
                                       static_cast<size_t>(len));
        if (rc != ALTC264_OK)
            LOGW("altc264_set_extradata rc=%d len=%d", rc, static_cast<int>(len));
    }
    env->ReleaseByteArrayElements(data, bytes, JNI_ABORT);
}

JNIEXPORT void JNICALL
Java_AmbientMvcPlayer_nativeSendData(JNIEnv* env, jclass, jbyteArray data, jlong ptsUs, jboolean hasPts) {
    if (data == nullptr)
        return;
    jsize len = env->GetArrayLength(data);
    if (len <= 0)
        return;
    jbyte* bytes = env->GetByteArrayElements(data, nullptr);
    if (bytes == nullptr)
        return;
    std::lock_guard<std::mutex> lk(gDecMutex);
    if (gDec != nullptr) {
        int rc = altc264_send_data(gDec, reinterpret_cast<const uint8_t*>(bytes),
                                   static_cast<size_t>(len), static_cast<int64_t>(ptsUs),
                                   hasPts == JNI_TRUE ? 1 : 0);
        if (rc != ALTC264_OK)
            LOGW("altc264_send_data rc=%d len=%d", rc, static_cast<int>(len));
        drainPicturesLocked();
    }
    env->ReleaseByteArrayElements(data, bytes, JNI_ABORT);
}

JNIEXPORT void JNICALL
Java_AmbientMvcPlayer_nativeDrain(JNIEnv*, jclass) {
    std::lock_guard<std::mutex> lk(gDecMutex);
    if (gDec != nullptr) {
        altc264_drain(gDec);
        drainPicturesLocked();
    }
}

JNIEXPORT jint JNICALL
Java_AmbientMvcPlayer_nativeQueuedFrames(JNIEnv*, jclass) {
    std::lock_guard<std::mutex> lk(gFrameMutex);
    return static_cast<jint>(gQueue.size());
}

JNIEXPORT jint JNICALL
Java_AmbientMvcPlayer_nativeWidth(JNIEnv*, jclass) {
    return static_cast<jint>(gWidth.load(std::memory_order_relaxed));
}

JNIEXPORT jint JNICALL
Java_AmbientMvcPlayer_nativeHeight(JNIEnv*, jclass) {
    return static_cast<jint>(gHeight.load(std::memory_order_relaxed));
}

JNIEXPORT jlong JNICALL
Java_AmbientMvcPlayer_nativeFrameCount(JNIEnv*, jclass) {
    return static_cast<jlong>(gFrameCount.load(std::memory_order_relaxed));
}

JNIEXPORT jlong JNICALL
Java_AmbientMvcPlayer_nativeShownCount(JNIEnv*, jclass) {
    return static_cast<jlong>(gShownCount.load(std::memory_order_relaxed));
}

JNIEXPORT jlong JNICALL
Java_AmbientMvcPlayer_nativeBlitSkipped(JNIEnv*, jclass) {
    return static_cast<jlong>(gBlitSkipped.load(std::memory_order_relaxed));
}

JNIEXPORT jlong JNICALL
Java_AmbientMvcPlayer_nativeBlitCalls(JNIEnv*, jclass) {
    return static_cast<jlong>(gBlitCalls.load(std::memory_order_relaxed));
}

JNIEXPORT jlong JNICALL
Java_AmbientMvcPlayer_nativeErrorCount(JNIEnv*, jclass) {
    std::lock_guard<std::mutex> lk(gDecMutex);
    return gDec != nullptr ? static_cast<jlong>(altc264_error_count(gDec)) : 0;
}

JNIEXPORT void JNICALL
Java_AmbientMvcPlayer_nativeSetClock(JNIEnv*, jclass, jlong posUs, jboolean playing, jfloat speed) {
    gClockUs.store(static_cast<int64_t>(posUs), std::memory_order_relaxed);
    gPlaying.store(playing == JNI_TRUE, std::memory_order_relaxed);
    gSpeed.store(static_cast<float>(speed), std::memory_order_relaxed);
}

} // extern "C"
