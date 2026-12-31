// KuruPlayer multi-layer HEVC video pipeline.
//
// Decodes HEVC elementary streams that stock Android MediaCodec cannot use
// fully: HEVC with a separate alpha layer (YUVA output, real transparency)
// and MV-HEVC two-view streams (both views decoded and packed side-by-side
// for the existing SBS stereo shader). Uses FFmpeg's multilayer HEVC decoder
// (ffmpeg-master snapshot) statically linked inside this library, and renders
// YUV(A) frames straight into the Unity destination RenderTexture on the GL
// thread (same blit model as ambient_mvc.cpp).
//
// Java (AmbientHevcLayerPlayer) owns the Media3 extractor and feeds access
// units (length-prefixed MP4 NALs) with timestamps; this library only decodes,
// queues frames, and blits the frame selected by the playback clock supplied
// from AmbientMediaVideo.

#include <jni.h>
#include <GLES3/gl3.h>
#include <GLES2/gl2ext.h>
#include <android/log.h>

#include <atomic>
#include <cstdint>
#include <cstring>
#include <deque>
#include <memory>
#include <mutex>
#include <vector>

extern "C" {
#include "libavcodec/avcodec.h"
#include "libavutil/frame.h"
#include "libavutil/opt.h"
#include "libavutil/pixdesc.h"
#include "libavutil/stereo3d.h"
}

#define LOG_TAG "AmbientHevc"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, LOG_TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, LOG_TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, LOG_TAG, __VA_ARGS__)

#ifndef GL_FRAMEBUFFER_SRGB
#define GL_FRAMEBUFFER_SRGB 0x8DB9
#endif

namespace {

constexpr int kModeAlpha = 1;
constexpr int kModeMultiview = 2;

// Decoded frame ready for GL upload. Planes are 8-bit tightly packed unless
// alpha is present (extra plane a). For multiview the frame is SBS packed:
// width = 2 * per-view width, chromaWidth = 2 * per-view chroma width.
struct DecodedFrame {
    int width = 0;
    int height = 0;
    int chromaWidth = 0;
    int chromaHeight = 0;
    bool hasAlpha = false;
    bool multiview = false;
    std::vector<uint8_t> y;
    std::vector<uint8_t> cb;
    std::vector<uint8_t> cr;
    std::vector<uint8_t> a;
    int64_t ptsUs = 0;
    uint64_t serial = 0;
};

struct SingleView {
    int width = 0;
    int height = 0;
    int chromaWidth = 0;
    int chromaHeight = 0;
    bool hasAlpha = false;
    int view = 0; // 1 = left, 2 = right, 0 = unknown
    std::vector<uint8_t> y, cb, cr, a;
    int64_t ptsUs = 0;
    bool valid = false;
};

// ---- decoder state -------------------------------------------------------

std::mutex gDecMutex;
AVCodecContext* gCtx = nullptr;
std::vector<uint8_t> gExtradata;  // Annex-B parameter sets from Java
std::vector<uint8_t> gConverted;  // scratch buffer for Annex-B packets
bool gNeedPs = false;
int gMode = 0;
int gThreads = 4;
bool gEof = false;
int64_t gLastFramePtsUs = 0;
int64_t gLastFallbackPtsUs = 0;
SingleView gPendingView;
int64_t gDecodeFrames = 0;
int64_t gDecodeErrors = 0;
bool gLoggedFirstFrame = false;

// ---- queue / display state ----------------------------------------------

std::mutex gFrameMutex;
std::deque<std::shared_ptr<DecodedFrame>> gQueue;
std::shared_ptr<DecodedFrame> gDisplay;
uint64_t gSerialCounter = 0;

std::atomic<uint64_t> gFrameCount{0};
std::atomic<uint64_t> gShownCount{0};
std::atomic<uint64_t> gBlitSkipped{0};
std::atomic<uint64_t> gBlitCalls{0};
std::atomic<int> gPerEyeWidth{0};
std::atomic<int> gPerEyeHeight{0};
std::atomic<int> gRenderWidth{0};
std::atomic<int> gRenderHeight{0};
std::atomic<int> gDisplayWidth{0};
std::atomic<int> gDisplayHeight{0};
std::atomic<int> gFrameHasAlphaCount{0};
std::atomic<int64_t> gClockUs{0};
std::atomic<bool> gPlaying{false};
std::atomic<float> gSpeed{1.0f};
std::atomic<uint64_t> gDecodeErrorCount{0};
std::atomic<uint64_t> gDecodeFrameCount{0};

// GL side (only touched on the Unity render thread inside BlitEvent).
std::atomic<int> gDestTex{0};
std::atomic<int> gDestW{0};
std::atomic<int> gDestH{0};
GLuint gProgram = 0;
GLuint gVao = 0;
GLuint gVbo = 0;
GLuint gFbo = 0;
GLuint gTex[4] = {0, 0, 0, 0};
int gTexW = 0;
int gTexH = 0;
int gTexCW = 0;
int gTexCH = 0;
bool gTexHasAlpha = false;
uint64_t gUploadedSerial = 0;

// ---- helpers -------------------------------------------------------------

int64_t FramePtsUs(const AVFrame* f, int64_t fallback)
{
    int64_t p = f->pts;
    if (p == AV_NOPTS_VALUE)
        p = f->best_effort_timestamp;
    if (p == AV_NOPTS_VALUE)
        p = fallback;
    return p;
}

int FrameViewFromSideData(const AVFrame* f)
{
    if (f->nb_side_data <= 0)
        return 0;
    for (int i = 0; i < f->nb_side_data; i++) {
        const AVFrameSideData* sd = f->side_data[i];
        if (sd == nullptr)
            continue;
        if (sd->type == AV_FRAME_DATA_STEREO3D && sd->size >= (int)sizeof(AVStereo3D) && sd->data != nullptr) {
            const AVStereo3D* st = reinterpret_cast<const AVStereo3D*>(sd->data);
            if (st->view == AV_STEREO3D_VIEW_LEFT)
                return 1;
            if (st->view == AV_STEREO3D_VIEW_RIGHT)
                return 2;
        }
    }
    for (int i = 0; i < f->nb_side_data; i++) {
        const AVFrameSideData* sd = f->side_data[i];
        if (sd != nullptr && sd->type == AV_FRAME_DATA_VIEW_ID && sd->size >= (int)sizeof(int) && sd->data != nullptr) {
            int viewId = *reinterpret_cast<const int*>(sd->data);
            return viewId == 0 ? 1 : 2;
        }
    }
    return 0;
}

void CopyPlaneTo(const uint8_t* src, int srcStride, int bitDepth, uint8_t* dst, int dstStride,
                 int width, int height, int xOffset)
{
    if (src == nullptr || dst == nullptr || width <= 0 || height <= 0)
        return;
    if (bitDepth <= 8) {
        for (int y = 0; y < height; y++)
            std::memcpy(dst + (size_t)y * dstStride + xOffset, src + (size_t)srcStride * y, (size_t)width);
        return;
    }
    int shift = bitDepth - 8;
    if (shift < 0)
        shift = 0;
    for (int y = 0; y < height; y++) {
        const uint16_t* s = reinterpret_cast<const uint16_t*>(src + (size_t)srcStride * y);
        uint8_t* d = dst + (size_t)y * dstStride + xOffset;
        for (int x = 0; x < width; x++)
            d[x] = static_cast<uint8_t>(s[x] >> shift);
    }
}

bool FillViewFromFrame(const AVFrame* f, int64_t ptsUs, SingleView& out)
{
    const AVPixFmtDescriptor* desc = av_pix_fmt_desc_get((AVPixelFormat)f->format);
    if (desc == nullptr || f->width <= 0 || f->height <= 0 || f->data[0] == nullptr)
        return false;
    bool hasAlpha = (desc->flags & AV_PIX_FMT_FLAG_ALPHA) != 0 && f->data[3] != nullptr;
    int lumaBit = desc->comp[0].depth > 8 ? desc->comp[0].depth : 8;
    int chromaBit = desc->comp[1].depth > 8 ? desc->comp[1].depth : 8;
    bool hasChroma = f->data[1] != nullptr && f->data[2] != nullptr;
    int cw = hasChroma ? (f->width + 1) / 2 : 0;
    int ch = hasChroma ? (f->height + 1) / 2 : 0;

    out.width = f->width;
    out.height = f->height;
    out.chromaWidth = cw;
    out.chromaHeight = ch;
    out.hasAlpha = hasAlpha;
    out.view = FrameViewFromSideData(f);
    out.ptsUs = ptsUs;
    out.y.assign((size_t)f->width * f->height, 0);
    CopyPlaneTo(f->data[0], f->linesize[0], lumaBit, out.y.data(), f->width, f->width, f->height, 0);
    if (hasChroma) {
        out.cb.assign((size_t)cw * ch, 0);
        out.cr.assign((size_t)cw * ch, 0);
        CopyPlaneTo(f->data[1], f->linesize[1], chromaBit, out.cb.data(), cw, cw, ch, 0);
        CopyPlaneTo(f->data[2], f->linesize[2], chromaBit, out.cr.data(), cw, cw, ch, 0);
    } else {
        out.cb.clear();
        out.cr.clear();
    }
    if (hasAlpha) {
        out.a.assign((size_t)f->width * f->height, 255);
        int alphaBit = desc->comp[3].depth > 8 ? desc->comp[3].depth : 8;
        CopyPlaneTo(f->data[3], f->linesize[3], alphaBit, out.a.data(), f->width, f->width, f->height, 0);
    } else {
        out.a.clear();
    }
    out.valid = true;
    return true;
}

void PushFrame(std::shared_ptr<DecodedFrame> frame)
{
    if (!frame)
        return;
    {
        std::lock_guard<std::mutex> lk(gFrameMutex);
        // Bound memory even if Java gets ahead: a 4K SBS frame is ~25 MB.
        const size_t kMaxQueued = 8;
        while (gQueue.size() >= kMaxQueued)
            gQueue.pop_front();
        gQueue.push_back(frame);
    }
    gFrameCount.fetch_add(1, std::memory_order_relaxed);
    gDecodeFrameCount.fetch_add(1, std::memory_order_relaxed);
    int ew = frame->multiview ? frame->width / 2 : frame->width;
    if (gPerEyeWidth.load(std::memory_order_relaxed) != ew ||
        gPerEyeHeight.load(std::memory_order_relaxed) != frame->height) {
        gPerEyeWidth.store(ew, std::memory_order_relaxed);
        gPerEyeHeight.store(frame->height, std::memory_order_relaxed);
        // Cap the Unity destination size: decode stays full resolution, the
        // GL blit scales the texture quad into the RenderTexture. This keeps
        // the 4K two-view SBS target at 3840x1080 instead of 7680x2160.
        const int kMaxEyeWidth = 1920;
        int eyeW = ew, eyeH = frame->height;
        if (eyeW > kMaxEyeWidth) {
            eyeH = (int)((int64_t)eyeH * kMaxEyeWidth / eyeW);
            eyeW = kMaxEyeWidth;
        }
        if (eyeH < 2) eyeH = 2;
        gDisplayWidth.store(eyeW, std::memory_order_relaxed);
        gDisplayHeight.store(eyeH, std::memory_order_relaxed);
        gRenderWidth.store(frame->multiview ? eyeW * 2 : eyeW, std::memory_order_relaxed);
        gRenderHeight.store(eyeH, std::memory_order_relaxed);
        LOGI("frame size %dx%d perEye=%dx%d render=%dx%d%s", frame->width, frame->height, ew,
             frame->height, gRenderWidth.load(), eyeH, frame->multiview ? " multiview" : "");
    }
    if (frame->hasAlpha)
        gFrameHasAlphaCount.fetch_add(1, std::memory_order_relaxed);
    gFrameHasAlphaCount.store(frame->hasAlpha ? 1000000 + (int)(gFrameCount.load() % 100000) : 0);
}

std::shared_ptr<DecodedFrame> MakeSBSFrame(const SingleView& left, const SingleView& right)
{
    if (!left.valid)
        return nullptr;
    const SingleView& r = right.valid ? right : left;
    auto f = std::make_shared<DecodedFrame>();
    f->multiview = true;
    f->width = left.width * 2;
    f->height = left.height;
    f->chromaWidth = left.chromaWidth > 0 ? left.chromaWidth * 2 : 0;
    f->chromaHeight = left.chromaHeight;
    f->hasAlpha = false;
    f->ptsUs = left.ptsUs;
    int stride = f->width;
    f->y.assign((size_t)stride * f->height, 0);
    for (int y = 0; y < left.height; y++) {
        std::memcpy(f->y.data() + (size_t)y * stride, left.y.data() + (size_t)y * left.width, (size_t)left.width);
        if (r.width > 0 && r.height == left.height)
            std::memcpy(f->y.data() + (size_t)y * stride + left.width, r.y.data() + (size_t)y * r.width, (size_t)r.width);
        else
            std::memcpy(f->y.data() + (size_t)y * stride + left.width, left.y.data() + (size_t)y * left.width, (size_t)left.width);
    }
    if (left.chromaWidth > 0 && left.chromaHeight > 0) {
        int cstride = f->chromaWidth;
        int cl = left.chromaWidth;
        int cr = r.chromaWidth > 0 ? r.chromaWidth : cl;
        f->cb.assign((size_t)cstride * f->chromaHeight, 128);
        f->cr.assign((size_t)cstride * f->chromaHeight, 128);
        for (int y = 0; y < f->chromaHeight; y++) {
            std::memcpy(f->cb.data() + (size_t)y * cstride, left.cb.data() + (size_t)y * cl, (size_t)cl);
            std::memcpy(f->cr.data() + (size_t)y * cstride, left.cr.data() + (size_t)y * cl, (size_t)cl);
            const uint8_t* rcb = r.cb.empty() ? left.cb.data() : r.cb.data();
            const uint8_t* rcr = r.cr.empty() ? left.cr.data() : r.cr.data();
            std::memcpy(f->cb.data() + (size_t)y * cstride + cl, rcb + (size_t)y * cr, (size_t)cr);
            std::memcpy(f->cr.data() + (size_t)y * cstride + cl, rcr + (size_t)y * cr, (size_t)cr);
        }
    }
    f->serial = ++gSerialCounter;
    return f;
}

std::shared_ptr<DecodedFrame> MakeAlphaFrame(const SingleView& v)
{
    if (!v.valid)
        return nullptr;
    auto f = std::make_shared<DecodedFrame>();
    f->multiview = false;
    f->width = v.width;
    f->height = v.height;
    f->chromaWidth = v.chromaWidth;
    f->chromaHeight = v.chromaHeight;
    f->hasAlpha = v.hasAlpha;
    f->ptsUs = v.ptsUs;
    f->y = v.y;
    f->cb = v.cb;
    f->cr = v.cr;
    f->a = v.a;
    f->serial = ++gSerialCounter;
    return f;
}

void EmitViewFrame(SingleView&& view)
{
    if (!view.valid)
        return;
    if (gMode == kModeAlpha) {
        auto frame = MakeAlphaFrame(view);
        if (frame)
            PushFrame(frame);
        return;
    }
    // Multiview: pair left and right frames of the same access unit.
    if (!gPendingView.valid) {
        gPendingView = std::move(view);
        return;
    }
    int64_t delta = view.ptsUs - gPendingView.ptsUs;
    if (delta < 0) delta = -delta;
    if (delta <= 1500) {
        SingleView* left = &gPendingView;
        SingleView* right = &view;
        if (view.view == 1 && gPendingView.view == 2)
            std::swap(left, right);
        auto frame = MakeSBSFrame(*left, *right);
        gPendingView.valid = false;
        if (frame)
            PushFrame(frame);
        return;
    }
    if (view.ptsUs >= gPendingView.ptsUs) {
        auto mono = MakeSBSFrame(gPendingView, gPendingView);
        gPendingView = std::move(view);
        if (mono)
            PushFrame(mono);
    } else {
        auto mono = MakeSBSFrame(view, view);
        if (mono)
            PushFrame(mono);
    }
}

void FlushPendingView()
{
    if (gMode == kModeMultiview && gPendingView.valid) {
        auto mono = MakeSBSFrame(gPendingView, gPendingView);
        gPendingView.valid = false;
        if (mono)
            PushFrame(mono);
    }
}

// Must be called with gDecMutex held.
void ReceiveFramesLocked()
{
    if (gCtx == nullptr)
        return;
    AVFrame* frame = av_frame_alloc();
    if (frame == nullptr)
        return;
    for (;;) {
        int rc = avcodec_receive_frame(gCtx, frame);
        if (rc == AVERROR(EAGAIN) || rc == AVERROR_EOF)
            break;
        if (rc < 0) {
            gDecodeErrors++;
            gDecodeErrorCount.fetch_add(1, std::memory_order_relaxed);
            break;
        }
        gDecodeFrames++;
        gLastFallbackPtsUs += 33333;
        int64_t pts = FramePtsUs(frame, gLastFallbackPtsUs);
        if (pts > gLastFramePtsUs - 1000000)
            gLastFramePtsUs = pts;
        if (!gLoggedFirstFrame) {
            gLoggedFirstFrame = true;
            const AVPixFmtDescriptor* d = av_pix_fmt_desc_get((AVPixelFormat)frame->format);
            LOGI("first frame pix_fmt=%s %dx%d alpha=%d view=%d pts=%lldus",
                 av_get_pix_fmt_name((AVPixelFormat)frame->format), frame->width, frame->height,
                 d && (d->flags & AV_PIX_FMT_FLAG_ALPHA) ? 1 : 0, FrameViewFromSideData(frame),
                 (long long)pts);
        }
        SingleView view;
        if (FillViewFromFrame(frame, pts, view))
            EmitViewFrame(std::move(view));
        av_frame_unref(frame);
    }
    av_frame_free(&frame);
}

// Must be called with gDecMutex held.
bool SendAnnexBPacketLocked(const uint8_t* data, int size, int64_t ptsUs)
{
    if (gCtx == nullptr || data == nullptr || size <= 0)
        return false;
    AVPacket* pkt = av_packet_alloc();
    if (pkt == nullptr)
        return false;
    if (av_new_packet(pkt, size) < 0) {
        av_packet_free(&pkt);
        return false;
    }
    std::memcpy(pkt->data, data, (size_t)size);
    pkt->pts = ptsUs;
    pkt->dts = ptsUs;
    pkt->flags = AV_PKT_FLAG_KEY;
    int rc = avcodec_send_packet(gCtx, pkt);
    av_packet_free(&pkt);
    if (rc < 0 && rc != AVERROR(EAGAIN)) {
        gDecodeErrors++;
        gDecodeErrorCount.fetch_add(1, std::memory_order_relaxed);
        if (gDecodeErrors <= 5)
            LOGW("send_packet failed rc=%d pts=%lld", rc, (long long)ptsUs);
        return false;
    }
    ReceiveFramesLocked();
    return true;
}

// Must be called with gDecMutex held.
void CloseDecoderLocked()
{
    if (gCtx != nullptr)
        avcodec_free_context(&gCtx);
    gCtx = nullptr;
    gEof = false;
    gNeedPs = false;
    gDecodeFrames = 0;
    gLastFramePtsUs = 0;
    gLastFallbackPtsUs = 0;
    gPendingView = SingleView();
    gLoggedFirstFrame = false;
}

// Convert length-prefixed MP4 NALs (4-byte big-endian) to Annex-B. Data that
// already starts with a start code is copied verbatim.
void ToAnnexB(const uint8_t* data, int size, std::vector<uint8_t>& out)
{
    out.clear();
    if (size <= 0)
        return;
    bool annexB = size >= 4 && data[0] == 0 && data[1] == 0 &&
                  (data[2] == 1 || (data[2] == 0 && data[3] == 1));
    if (annexB) {
        out.insert(out.end(), data, data + size);
        return;
    }
    out.reserve((size_t)size + 16);
    int p = 0;
    while (p + 4 <= size) {
        uint32_t n = ((uint32_t)data[p] << 24) | ((uint32_t)data[p + 1] << 16) |
                     ((uint32_t)data[p + 2] << 8) | (uint32_t)data[p + 3];
        p += 4;
        if (n == 0 || p + (int)n > size)
            break;
        static const uint8_t kStart[4] = {0, 0, 0, 1};
        out.insert(out.end(), kStart, kStart + 4);
        out.insert(out.end(), data + p, data + p + n);
        p += (int)n;
    }
    if (out.empty())
        out.insert(out.end(), data, data + size);
}

// Must be called with gDecMutex held.
bool EnsureDecoderLocked()
{
    if (gCtx != nullptr)
        return true;
    const AVCodec* codec = avcodec_find_decoder(AV_CODEC_ID_HEVC);
    if (codec == nullptr) {
        LOGE("HEVC decoder missing from FFmpeg build");
        return false;
    }
    AVCodecContext* ctx = avcodec_alloc_context3(codec);
    if (ctx == nullptr)
        return false;
    ctx->thread_count = gThreads > 0 ? gThreads : 4;
    ctx->thread_type = FF_THREAD_FRAME;
    if (!gExtradata.empty()) {
        ctx->extradata = static_cast<uint8_t*>(av_mallocz(gExtradata.size() + AV_INPUT_BUFFER_PADDING_SIZE));
        if (ctx->extradata != nullptr) {
            std::memcpy(ctx->extradata, gExtradata.data(), gExtradata.size());
            ctx->extradata_size = (int)gExtradata.size();
        }
    }
    if (gMode == kModeMultiview) {
        int viewId = -1; // decode and output all layers/views
        int rc = av_opt_set_array(ctx, "view_ids", AV_OPT_SEARCH_CHILDREN, 0, 1, AV_OPT_TYPE_INT, &viewId);
        if (rc < 0)
            LOGW("view_ids set failed rc=%d", rc);
    }
    int rc = avcodec_open2(ctx, codec, nullptr);
    if (rc < 0) {
        LOGE("avcodec_open2 failed rc=%d", rc);
        avcodec_free_context(&ctx);
        return false;
    }
    gCtx = ctx;
    gEof = false;
    gNeedPs = !gExtradata.empty();
    gDecodeFrames = 0;
    gLastFramePtsUs = 0;
    gLastFallbackPtsUs = 0;
    gPendingView = SingleView();
    gLoggedFirstFrame = false;
    LOGI("decoder opened mode=%d threads=%d extradata=%zu", gMode, ctx->thread_count, gExtradata.size());
    return true;
}

// ---- GL rendering --------------------------------------------------------

GLuint CompileShader(GLenum type, const char* source)
{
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

bool BuildProgram()
{
    if (gProgram != 0 && glIsProgram(gProgram))
        return true;
    gProgram = 0;
    static const char* kVertex =
        "#version 300 es\n"
        "layout(location = 0) in vec2 aPos;\n"
        "layout(location = 1) in vec2 aUv;\n"
        "out vec2 vUv;\n"
        "void main() {\n"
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
        "uniform sampler2D uTexA;\n"
        "uniform float uHasAlpha;\n"
        "out vec4 fragColor;\n"
        "void main() {\n"
        "  float y = (texture(uTexY, vUv).r - 16.0 / 255.0) * (255.0 / 219.0);\n"
        "  float cb = (texture(uTexCb, vUv).r - 128.0 / 255.0) * (255.0 / 224.0);\n"
        "  float cr = (texture(uTexCr, vUv).r - 128.0 / 255.0) * (255.0 / 224.0);\n"
        "  vec3 rgb = vec3(y + 1.5748 * cr, y - 0.1873 * cb - 0.4681 * cr, y + 1.8556 * cb);\n"
        "  float alpha = mix(1.0, texture(uTexA, vUv).r, uHasAlpha);\n"
        "  fragColor = vec4(clamp(rgb, 0.0, 1.0), alpha);\n"
        "}\n";
    GLuint vs = CompileShader(GL_VERTEX_SHADER, kVertex);
    GLuint fs = CompileShader(GL_FRAGMENT_SHADER, kFragment);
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
    glUniform1i(glGetUniformLocation(gProgram, "uTexA"), 3);
    glUniform1i(glGetUniformLocation(gProgram, "uHasAlpha"), 0);
    glUseProgram(0);
    LOGI("GL program ready");
    return true;
}

void EnsureQuad()
{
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
    glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, 4 * sizeof(GLfloat), reinterpret_cast<void*>(0));
    glEnableVertexAttribArray(1);
    glVertexAttribPointer(1, 2, GL_FLOAT, GL_FALSE, 4 * sizeof(GLfloat), reinterpret_cast<void*>(2 * sizeof(GLfloat)));
    glBindVertexArray(0);
}

bool HasSrgbWriteControl()
{
    static int cached = -1;
    if (cached < 0) {
        const char* ext = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
        cached = (ext != nullptr &&
                  (std::strstr(ext, "GL_EXT_sRGB_write_control") != nullptr ||
                   std::strstr(ext, "GL_ARB_framebuffer_sRGB") != nullptr)) ? 1 : 0;
    }
    return cached == 1;
}

void UploadTextures(const DecodedFrame& f)
{
    bool recreate = gTex[0] == 0 || !glIsTexture(gTex[0]);
    if (recreate) {
        for (int i = 0; i < 4; i++) {
            if (gTex[i] && glIsTexture(gTex[i]))
                glDeleteTextures(1, &gTex[i]);
            gTex[i] = 0;
        }
        glGenTextures(4, gTex);
        gTexW = gTexH = gTexCW = gTexCH = 0;
    }
    for (int i = 0; i < 4; i++) {
        glActiveTexture(GL_TEXTURE0 + i);
        glBindTexture(GL_TEXTURE_2D, gTex[i]);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
    }
    glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
    bool sizeChanged = recreate || gTexW != f.width || gTexH != f.height ||
                       gTexCW != f.chromaWidth || gTexCH != f.chromaHeight || gTexHasAlpha != f.hasAlpha;
    static const uint8_t kGrey = 128;
    static const uint8_t kOpaque = 255;
    if (sizeChanged) {
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, gTex[0]);
        glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, f.width, f.height, 0, GL_RED, GL_UNSIGNED_BYTE, f.y.data());
        glActiveTexture(GL_TEXTURE1);
        glBindTexture(GL_TEXTURE_2D, gTex[1]);
        if (f.chromaWidth > 0 && f.chromaHeight > 0)
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, f.chromaWidth, f.chromaHeight, 0, GL_RED, GL_UNSIGNED_BYTE, f.cb.data());
        else
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, 1, 1, 0, GL_RED, GL_UNSIGNED_BYTE, &kGrey);
        glActiveTexture(GL_TEXTURE2);
        glBindTexture(GL_TEXTURE_2D, gTex[2]);
        if (f.chromaWidth > 0 && f.chromaHeight > 0)
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, f.chromaWidth, f.chromaHeight, 0, GL_RED, GL_UNSIGNED_BYTE, f.cr.data());
        else
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, 1, 1, 0, GL_RED, GL_UNSIGNED_BYTE, &kGrey);
        glActiveTexture(GL_TEXTURE3);
        glBindTexture(GL_TEXTURE_2D, gTex[3]);
        if (f.hasAlpha && !f.a.empty())
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, f.width, f.height, 0, GL_RED, GL_UNSIGNED_BYTE, f.a.data());
        else
            glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, 1, 1, 0, GL_RED, GL_UNSIGNED_BYTE, &kOpaque);
        gTexW = f.width;
        gTexH = f.height;
        gTexCW = f.chromaWidth;
        gTexCH = f.chromaHeight;
        gTexHasAlpha = f.hasAlpha;
    } else {
        glActiveTexture(GL_TEXTURE0);
        glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, f.width, f.height, GL_RED, GL_UNSIGNED_BYTE, f.y.data());
        if (f.chromaWidth > 0 && f.chromaHeight > 0) {
            glActiveTexture(GL_TEXTURE1);
            glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, f.chromaWidth, f.chromaHeight, GL_RED, GL_UNSIGNED_BYTE, f.cb.data());
            glActiveTexture(GL_TEXTURE2);
            glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, f.chromaWidth, f.chromaHeight, GL_RED, GL_UNSIGNED_BYTE, f.cr.data());
        }
        if (f.hasAlpha && !f.a.empty()) {
            glActiveTexture(GL_TEXTURE3);
            glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, f.width, f.height, GL_RED, GL_UNSIGNED_BYTE, f.a.data());
        }
    }
    glActiveTexture(GL_TEXTURE0);
}

void BlitEvent(int /*eventId*/)
{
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
        if (!gDisplay && !gQueue.empty() && clock <= gQueue.front()->ptsUs + 250000) {
            gDisplay = gQueue.front();
            gQueue.pop_front();
            popped++;
        }
        frame = gDisplay;
    }
    if (!frame)
        return;
    if (!BuildProgram())
        return;
    EnsureQuad();
    if (gVao == 0)
        return;
    if (gTex[0] == 0 || !glIsTexture(gTex[0]))
        gUploadedSerial = 0;

    GLint previousFbo = 0;
    GLint previousViewport[4] = {0, 0, 0, 0};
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

    // Alpha output is written unmodified into the destination RGBA texture;
    // the video screen shader applies transparency later.
    glDisable(GL_BLEND);
    glDisable(GL_DEPTH_TEST);
    glDisable(GL_CULL_FACE);
    if (canSrgbWrite)
        glDisable(GL_FRAMEBUFFER_SRGB);

    if (gFbo == 0 || !glIsFramebuffer(gFbo))
        glGenFramebuffers(1, &gFbo);
    glBindFramebuffer(GL_FRAMEBUFFER, gFbo);
    glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, static_cast<GLuint>(destTex), 0);
    if (glCheckFramebufferStatus(GL_FRAMEBUFFER) == GL_FRAMEBUFFER_COMPLETE) {
        glViewport(0, 0, destW, destH);
        bool uploaded = false;
        if (gUploadedSerial != frame->serial) {
            UploadTextures(*frame);
            gUploadedSerial = frame->serial;
            uploaded = true;
        }
        glUseProgram(gProgram);
        glBindVertexArray(gVao);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, gTex[0]);
        glActiveTexture(GL_TEXTURE1);
        glBindTexture(GL_TEXTURE_2D, gTex[1]);
        glActiveTexture(GL_TEXTURE2);
        glBindTexture(GL_TEXTURE_2D, gTex[2]);
        glActiveTexture(GL_TEXTURE3);
        glBindTexture(GL_TEXTURE_2D, gTex[3]);
        glUniform1f(glGetUniformLocation(gProgram, "uHasAlpha"), frame->hasAlpha ? 1.0f : 0.0f);
        glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
        if (uploaded) {
            gShownCount.fetch_add(1, std::memory_order_relaxed);
            if (popped > 1)
                gBlitSkipped.fetch_add(static_cast<uint64_t>(popped - 1), std::memory_order_relaxed);
        } else if (popped > 1) {
            gBlitSkipped.fetch_add(static_cast<uint64_t>(popped), std::memory_order_relaxed);
        }
    } else {
        LOGE("destination framebuffer incomplete");
    }
    for (int i = 0; i < 4; i++) {
        glActiveTexture(GL_TEXTURE0 + i);
        glBindTexture(GL_TEXTURE_2D, 0);
    }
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

extern "C" {

__attribute__((visibility("default")))
void AmbientHevc_SetDestination(int texture, int width, int height)
{
    gDestTex.store(texture, std::memory_order_relaxed);
    gDestW.store(width, std::memory_order_relaxed);
    gDestH.store(height, std::memory_order_relaxed);
    LOGI("destination %dx%d tex %d", width, height, texture);
}

__attribute__((visibility("default")))
void* AmbientHevc_BlitPointer()
{
    return reinterpret_cast<void*>(&BlitEvent);
}

JNIEXPORT jboolean JNICALL
Java_AmbientHevcLayerPlayer_nativeOpen(JNIEnv*, jclass, jint threads, jint mode)
{
    std::lock_guard<std::mutex> lk(gDecMutex);
    CloseDecoderLocked();
    {
        std::lock_guard<std::mutex> flk(gFrameMutex);
        gQueue.clear();
        gDisplay.reset();
    }
    gExtradata.clear();
    gConverted.clear();
    gMode = mode == kModeAlpha ? kModeAlpha : kModeMultiview;
    gThreads = threads > 0 ? threads : 4;
    gSerialCounter = 0;
    gUploadedSerial = 0;
    gFrameCount.store(0);
    gShownCount.store(0);
    gBlitSkipped.store(0);
    gBlitCalls.store(0);
    gDecodeErrors = 0;
    gDecodeErrorCount.store(0);
    gDecodeFrameCount.store(0);
    gPerEyeWidth.store(0);
    gPerEyeHeight.store(0);
    gRenderWidth.store(0);
    gRenderHeight.store(0);
    gDisplayWidth.store(0);
    gDisplayHeight.store(0);
    gFrameHasAlphaCount.store(0);
    gClockUs.store(0);
    gPlaying.store(false);
    gSpeed.store(1.0f);
    LOGI("native open mode=%d threads=%d", gMode, gThreads);
    return JNI_TRUE;
}

JNIEXPORT void JNICALL
Java_AmbientHevcLayerPlayer_nativeClose(JNIEnv*, jclass)
{
    std::lock_guard<std::mutex> lk(gDecMutex);
    CloseDecoderLocked();
    {
        std::lock_guard<std::mutex> flk(gFrameMutex);
        gQueue.clear();
        gDisplay.reset();
    }
    gExtradata.clear();
    gConverted.clear();
    gMode = 0;
    gPerEyeWidth.store(0);
    gPerEyeHeight.store(0);
    gRenderWidth.store(0);
    gRenderHeight.store(0);
    gFrameHasAlphaCount.store(0);
    LOGI("native close decoded=%lld errors=%lld", (long long)gDecodeFrames, (long long)gDecodeErrors);
}

JNIEXPORT void JNICALL
Java_AmbientHevcLayerPlayer_nativeSetExtradata(JNIEnv* env, jclass, jbyteArray data)
{
    if (data == nullptr)
        return;
    jsize len = env->GetArrayLength(data);
    std::vector<uint8_t> bytes((size_t)len);
    if (len > 0)
        env->GetByteArrayRegion(data, 0, len, reinterpret_cast<jbyte*>(bytes.data()));
    std::lock_guard<std::mutex> lk(gDecMutex);
    CloseDecoderLocked();
    // Media3 hands HEVC csd arrays as Annex-B parameter-set NALs. Ensure
    // start codes even if a caller passes a raw NAL without one.
    gExtradata.clear();
    if (len > 0) {
        bool annexB = len >= 4 && bytes[0] == 0 && bytes[1] == 0 &&
                      (bytes[2] == 1 || (bytes[2] == 0 && bytes[3] == 1));
        if (annexB) {
            gExtradata = std::move(bytes);
        } else {
            static const uint8_t kStart[4] = {0, 0, 0, 1};
            gExtradata.insert(gExtradata.end(), kStart, kStart + 4);
            gExtradata.insert(gExtradata.end(), bytes.begin(), bytes.end());
        }
    }
    LOGI("extradata %zu bytes", gExtradata.size());
}

JNIEXPORT void JNICALL
Java_AmbientHevcLayerPlayer_nativeReset(JNIEnv*, jclass)
{
    std::lock_guard<std::mutex> lk(gDecMutex);
    {
        std::lock_guard<std::mutex> flk(gFrameMutex);
        gQueue.clear();
        gDisplay.reset();
    }
    gPendingView = SingleView();
    gLastFramePtsUs = 0;
    gLastFallbackPtsUs = 0;
    gEof = false;
    if (gCtx != nullptr) {
        avcodec_flush_buffers(gCtx);
        // Re-inject CSD parameter sets after a flush: layer-1 SPS/PPS live
        // only in the MP4 lhvC box (not near arbitrary seek points in-band).
        gNeedPs = !gExtradata.empty();
    }
    gDecodeErrors = 0;
    LOGI("native reset");
}

JNIEXPORT void JNICALL
Java_AmbientHevcLayerPlayer_nativeSendData(JNIEnv* env, jclass, jbyteArray data, jlong ptsUs, jboolean hasPts)
{
    if (data == nullptr)
        return;
    jsize len = env->GetArrayLength(data);
    if (len <= 0)
        return;
    std::vector<uint8_t> bytes((size_t)len);
    env->GetByteArrayRegion(data, 0, len, reinterpret_cast<jbyte*>(bytes.data()));
    std::lock_guard<std::mutex> lk(gDecMutex);
    if (!EnsureDecoderLocked())
        return;
    if (gEof) {
        avcodec_flush_buffers(gCtx);
        gEof = false;
        gNeedPs = !gExtradata.empty();
    }
    if (gNeedPs && !gExtradata.empty()) {
        gNeedPs = false;
        SendAnnexBPacketLocked(gExtradata.data(), (int)gExtradata.size(), AV_NOPTS_VALUE);
    }
    ToAnnexB(bytes.data(), len, gConverted);
    if (gConverted.empty())
        return;
    SendAnnexBPacketLocked(gConverted.data(), (int)gConverted.size(), hasPts ? (int64_t)ptsUs : AV_NOPTS_VALUE);
}

JNIEXPORT void JNICALL
Java_AmbientHevcLayerPlayer_nativeDrain(JNIEnv*, jclass)
{
    std::lock_guard<std::mutex> lk(gDecMutex);
    if (gCtx == nullptr || gEof)
        return;
    avcodec_send_packet(gCtx, nullptr);
    ReceiveFramesLocked();
    FlushPendingView();
    gEof = true;
    LOGI("drain decoded=%lld errors=%lld", (long long)gDecodeFrames, (long long)gDecodeErrors);
}

JNIEXPORT jint JNICALL
Java_AmbientHevcLayerPlayer_nativeQueuedFrames(JNIEnv*, jclass)
{
    std::lock_guard<std::mutex> lk(gFrameMutex);
    return (jint)gQueue.size();
}

JNIEXPORT jint JNICALL
Java_AmbientHevcLayerPlayer_nativeDisplayWidth(JNIEnv*, jclass) { return gDisplayWidth.load(); }

JNIEXPORT jint JNICALL
Java_AmbientHevcLayerPlayer_nativeDisplayHeight(JNIEnv*, jclass) { return gDisplayHeight.load(); }

JNIEXPORT jint JNICALL
Java_AmbientHevcLayerPlayer_nativeRenderWidth(JNIEnv*, jclass) { return gRenderWidth.load(); }

JNIEXPORT jint JNICALL
Java_AmbientHevcLayerPlayer_nativeRenderHeight(JNIEnv*, jclass) { return gRenderHeight.load(); }

JNIEXPORT jlong JNICALL
Java_AmbientHevcLayerPlayer_nativeFrameCount(JNIEnv*, jclass) { return (jlong)gFrameCount.load(); }

JNIEXPORT jlong JNICALL
Java_AmbientHevcLayerPlayer_nativeShownCount(JNIEnv*, jclass) { return (jlong)gShownCount.load(); }

JNIEXPORT jlong JNICALL
Java_AmbientHevcLayerPlayer_nativeBlitSkipped(JNIEnv*, jclass) { return (jlong)gBlitSkipped.load(); }

JNIEXPORT jlong JNICALL
Java_AmbientHevcLayerPlayer_nativeBlitCalls(JNIEnv*, jclass) { return (jlong)gBlitCalls.load(); }

JNIEXPORT jlong JNICALL
Java_AmbientHevcLayerPlayer_nativeErrorCount(JNIEnv*, jclass) { return (jlong)gDecodeErrorCount.load(); }

JNIEXPORT jboolean JNICALL
Java_AmbientHevcLayerPlayer_nativeFrameHasAlpha(JNIEnv*, jclass) { return gFrameHasAlphaCount.load() >= 1000000 ? JNI_TRUE : JNI_FALSE; }

JNIEXPORT void JNICALL
Java_AmbientHevcLayerPlayer_nativeSetClock(JNIEnv*, jclass, jlong posUs, jboolean playing, jfloat speed)
{
    gClockUs.store((int64_t)posUs, std::memory_order_relaxed);
    gPlaying.store(playing == JNI_TRUE, std::memory_order_relaxed);
    gSpeed.store((float)speed, std::memory_order_relaxed);
}

} // extern "C"
