// JNI bridge between KuruPlayer's Java voice layer and the TinyASR C API
// (https://github.com/dkaraush/tinyasr, GPL-3.0-or-later). TinyASR is linked
// statically into this shared library (libtinyasr.a built for
// aarch64-linux-android with --features c-api).

#define _GNU_SOURCE

#include <jni.h>
#include <sched.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <string>
#include <vector>

#include "tinyasr.h"
#include "tinylid.h"

namespace {

struct TinyHandle {
    tinyasr_models *models = nullptr;
    TinylidModel *lid = nullptr;
};

static std::string g_lastError;

static void setError(const char *message) {
    g_lastError = message == nullptr ? "" : message;
}

static bool readAll(const char *path, std::vector<uint8_t> &out) {
    if (path == nullptr || path[0] == '\0') return false;
    FILE *f = fopen(path, "rb");
    if (f == nullptr) return false;
    if (fseek(f, 0, SEEK_END) != 0) {
        fclose(f);
        return false;
    }
    long size = ftell(f);
    if (size <= 0) {
        fclose(f);
        return false;
    }
    rewind(f);
    out.resize((size_t) size);
    size_t got = fread(out.data(), 1, out.size(), f);
    fclose(f);
    if (got != out.size()) return false;
    return true;
}

// Pins the calling thread to the fastest CPU cluster and returns its core
// count, as recommended by the TinyASR header. Returns 0 when the sysfs
// capacity files are not readable (nothing is pinned in that case).
static int pinToBigCores() {
    int cap[CPU_SETSIZE];
    int n = 0;
    int maxCap = 0;
    for (; n < CPU_SETSIZE; n++) {
        char path[80];
        snprintf(path, sizeof(path), "/sys/devices/system/cpu/cpu%d/cpu_capacity", n);
        FILE *f = fopen(path, "r");
        if (f == nullptr) break;
        int value = 0;
        if (fscanf(f, "%d", &value) != 1) value = 0;
        fclose(f);
        cap[n] = value;
        if (value > maxCap) maxCap = value;
    }
    if (n <= 0 || maxCap <= 0) return 0;

    cpu_set_t set;
    CPU_ZERO(&set);
    int big = 0;
    for (int i = 0; i < n; i++) {
        if (cap[i] * 10 >= maxCap * 9) {
            CPU_SET(i, &set);
            big++;
        }
    }
    if (big > 0) sched_setaffinity(0, sizeof(set), &set);
    return big;
}

static std::string jstr(JNIEnv *env, jstring value) {
    if (value == nullptr) return std::string();
    const char *chars = env->GetStringUTFChars(value, nullptr);
    if (chars == nullptr) return std::string();
    std::string result(chars);
    env->ReleaseStringUTFChars(value, chars);
    return result;
}

static jstring newJstr(JNIEnv *env, const char *value) {
    if (value == nullptr) return nullptr;
    return env->NewStringUTF(value);
}

} // namespace

extern "C" {

JNIEXPORT jstring JNICALL Java_AmbientTinyAsr_nativeLastError(JNIEnv *env, jclass) {
    return newJstr(env, g_lastError.c_str());
}

// Loads one TinyASR pack and the shared helpers (Silero VAD, tinylid, tinypar).
// Returns 0 on failure and stores the reason in nativeLastError().
JNIEXPORT jlong JNICALL Java_AmbientTinyAsr_nativeLoad(
        JNIEnv *env, jclass, jstring asrPath, jstring vadPath, jstring paraPath,
        jstring lidPath, jint threads) {
    std::string asr = jstr(env, asrPath);
    std::string vad = jstr(env, vadPath);
    std::string para = jstr(env, paraPath);
    std::string lidPathStr = jstr(env, lidPath);

    setError("");

    char err[512];
    err[0] = '\0';

    tinyasr_models *models = tinyasr_load_file(
            asr.c_str(), vad.empty() ? nullptr : vad.c_str(), err, sizeof(err));
    if (models == nullptr) {
        setError(err[0] != '\0' ? err : "tinyasr_load_file failed");
        return (jlong) 0;
    }

    if (!para.empty()) {
        if (!tinyasr_set_para_file(models, para.c_str(), err, sizeof(err))) {
            // Paragraph formatting is optional: keep the recognizer alive.
            char note[512];
            snprintf(note, sizeof(note), "tinypar: %s", err);
            setError(note);
        }
    }

    int big = pinToBigCores();
    int useThreads = (int) threads;
    if (useThreads <= 0) useThreads = big > 0 ? big : 1;
    if (big > 0 && useThreads > big) useThreads = big;
    tinyasr_set_threads(models, (uint32_t) (useThreads < 1 ? 1 : useThreads));

    TinyHandle *handle = new TinyHandle();
    handle->models = models;

    if (!lidPathStr.empty()) {
        std::vector<uint8_t> lidBytes;
        if (readAll(lidPathStr.c_str(), lidBytes)) {
            handle->lid = tinylid_load(lidBytes.data(), lidBytes.size());
            if (handle->lid != nullptr) {
                std::vector<uint8_t> vadBytes;
                if (!vad.empty() && readAll(vad.c_str(), vadBytes)) {
                    tinylid_set_vad(handle->lid, vadBytes.data(), vadBytes.size());
                }
                tinylid_set_threads(handle->lid, (uint32_t) (useThreads < 1 ? 1 : useThreads));
            }
        }
    }

    return (jlong) (intptr_t) handle;
}

JNIEXPORT void JNICALL Java_AmbientTinyAsr_nativeFree(
        JNIEnv *, jclass, jlong handleValue) {
    TinyHandle *handle = (TinyHandle *) (intptr_t) handleValue;
    if (handle == nullptr) return;
    if (handle->lid != nullptr) tinylid_free(handle->lid);
    if (handle->models != nullptr) tinyasr_free(handle->models);
    delete handle;
}

JNIEXPORT jstring JNICALL Java_AmbientTinyAsr_nativeLanguages(
        JNIEnv *env, jclass, jlong handleValue) {
    TinyHandle *handle = (TinyHandle *) (intptr_t) handleValue;
    if (handle == nullptr || handle->models == nullptr) return newJstr(env, "");
    std::string out;
    uint32_t count = tinyasr_lang_count(handle->models);
    for (uint32_t i = 0; i < count; i++) {
        const char *lang = tinyasr_lang(handle->models, i);
        if (lang == nullptr) continue;
        if (!out.empty()) out += ",";
        out += lang;
    }
    return newJstr(env, out.c_str());
}

// Returns "lang|probability" for the best candidate among `candidates`, or ""
// when there is no speech / no candidates.
JNIEXPORT jstring JNICALL Java_AmbientTinyAsr_nativeDetect(
        JNIEnv *env, jclass, jlong handleValue, jfloatArray pcm, jint count, jstring candidates) {
    TinyHandle *handle = (TinyHandle *) (intptr_t) handleValue;
    if (handle == nullptr || handle->lid == nullptr || pcm == nullptr) return newJstr(env, "");

    jsize length = env->GetArrayLength(pcm);
    if (count > 0 && count < length) length = count;
    if (length <= 0) return newJstr(env, "");

    std::string cand = jstr(env, candidates);
    if (cand.empty()) return newJstr(env, "");

    jfloat *elements = env->GetFloatArrayElements(pcm, nullptr);
    if (elements == nullptr) return newJstr(env, "");

    char lang[32];
    lang[0] = '\0';
    float probability = 0.0f;
    int32_t ok = tinylid_detect(handle->lid, elements, (size_t) length, cand.c_str(),
                                lang, sizeof(lang), &probability);
    env->ReleaseFloatArrayElements(pcm, elements, JNI_ABORT);

    if (ok != 1 || lang[0] == '\0') return newJstr(env, "");
    char out[96];
    snprintf(out, sizeof(out), "%s|%.4f", lang, probability);
    return newJstr(env, out);
}

JNIEXPORT jlong JNICALL Java_AmbientTinyAsr_nativeSessionNew(
        JNIEnv *env, jclass, jlong handleValue, jstring lang) {
    TinyHandle *handle = (TinyHandle *) (intptr_t) handleValue;
    if (handle == nullptr || handle->models == nullptr) return 0;
    std::string language = jstr(env, lang);
    char err[512];
    err[0] = '\0';
    tinyasr_session *session = tinyasr_session_new(
            handle->models, language.c_str(), nullptr, 0, 0, err, sizeof(err));
    if (session == nullptr) {
        setError(err[0] != '\0' ? err : "tinyasr_session_new failed");
        return 0;
    }
    return (jlong) session;
}

JNIEXPORT jstring JNICALL Java_AmbientTinyAsr_nativeSessionPush(
        JNIEnv *env, jclass, jlong sessionValue, jfloatArray pcm, jint count) {
    tinyasr_session *session = (tinyasr_session *) (intptr_t) sessionValue;
    if (session == nullptr || pcm == nullptr) return newJstr(env, "");
    jsize length = env->GetArrayLength(pcm);
    if (count > 0 && count < length) length = count;
    if (length <= 0) return newJstr(env, "");

    jfloat *elements = env->GetFloatArrayElements(pcm, nullptr);
    if (elements == nullptr) return newJstr(env, "");
    const char *result = tinyasr_session_push(session, elements, (size_t) length);
    jstring out = newJstr(env, result == nullptr ? "" : result);
    env->ReleaseFloatArrayElements(pcm, elements, JNI_ABORT);
    return out;
}

JNIEXPORT jstring JNICALL Java_AmbientTinyAsr_nativeSessionFinish(
        JNIEnv *env, jclass, jlong sessionValue) {
    tinyasr_session *session = (tinyasr_session *) (intptr_t) sessionValue;
    if (session == nullptr) return newJstr(env, "");
    const char *result = tinyasr_session_finish(session);
    return newJstr(env, result == nullptr ? "" : result);
}

JNIEXPORT void JNICALL Java_AmbientTinyAsr_nativeSessionFree(
        JNIEnv *, jclass, jlong sessionValue) {
    tinyasr_session *session = (tinyasr_session *) (intptr_t) sessionValue;
    if (session != nullptr) tinyasr_session_free(session);
}

JNIEXPORT jlong JNICALL Java_AmbientTinyAsr_nativeFileNew(
        JNIEnv *env, jclass, jlong handleValue, jstring lang, jint beam) {
    TinyHandle *handle = (TinyHandle *) (intptr_t) handleValue;
    if (handle == nullptr || handle->models == nullptr) return 0;
    std::string language = jstr(env, lang);
    char err[512];
    err[0] = '\0';
    tinyasr_file *file = tinyasr_file_new(
            handle->models, language.c_str(), (uint32_t) (beam <= 0 ? 4 : beam),
            err, sizeof(err));
    if (file == nullptr) {
        setError(err[0] != '\0' ? err : "tinyasr_file_new failed");
        return 0;
    }
    return (jlong) file;
}

JNIEXPORT void JNICALL Java_AmbientTinyAsr_nativeFilePush(
        JNIEnv *env, jclass, jlong fileValue, jfloatArray pcm, jint count) {
    tinyasr_file *file = (tinyasr_file *) (intptr_t) fileValue;
    if (file == nullptr || pcm == nullptr) return;
    jsize length = env->GetArrayLength(pcm);
    if (count > 0 && count < length) length = count;
    if (length <= 0) return;
    jfloat *elements = env->GetFloatArrayElements(pcm, nullptr);
    if (elements == nullptr) return;
    tinyasr_file_push(file, elements, (size_t) length);
    env->ReleaseFloatArrayElements(pcm, elements, JNI_ABORT);
}

JNIEXPORT void JNICALL Java_AmbientTinyAsr_nativeFileFinish(
        JNIEnv *, jclass, jlong fileValue) {
    tinyasr_file *file = (tinyasr_file *) (intptr_t) fileValue;
    if (file != nullptr) tinyasr_file_finish(file);
}

JNIEXPORT jstring JNICALL Java_AmbientTinyAsr_nativeFileNext(
        JNIEnv *env, jclass, jlong fileValue) {
    tinyasr_file *file = (tinyasr_file *) (intptr_t) fileValue;
    if (file == nullptr) return nullptr;
    const char *result = tinyasr_file_next(file);
    return result == nullptr ? nullptr : newJstr(env, result);
}

JNIEXPORT void JNICALL Java_AmbientTinyAsr_nativeFileFree(
        JNIEnv *, jclass, jlong fileValue) {
    tinyasr_file *file = (tinyasr_file *) (intptr_t) fileValue;
    if (file != nullptr) tinyasr_file_free(file);
}

} // extern "C"
