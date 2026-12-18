// Isolated Windows inference worker. Reads only the packaged Qwen model. The
// sole protocol is one bounded UTF-8 line per move on the parent's two pipes.
// Build with Build-DuelInference.ps1 against the same public ABI as the DLLs.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <chrono>
#include <cstdint>
#include <filesystem>
#include <iostream>
#include <cmath>
#include <stdexcept>
#include <string>
#include <vector>
#ifdef DUEL_CAPTURE_FEATURES
#include <fstream>
#include <cstring>
#endif
#include <llama.h>

namespace {
using namespace std;
using path = filesystem::path;
using Clock = chrono::steady_clock;
int elapsed(Clock::time_point t) {
    return static_cast<int>(chrono::duration_cast<chrono::milliseconds>(Clock::now() - t).count());
}

HMODULE module(const path &file) {
    HMODULE dll = LoadLibraryExW(file.c_str(), nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (!dll) throw runtime_error("DLL loading failed");
    return dll;
}

template<typename T>
T symbol(HMODULE dll, const char *name) {
    auto fn = GetProcAddress(dll, name);
    if (!fn) throw runtime_error(name);
    return reinterpret_cast<T>(fn);
}

#ifdef DUEL_CAPTURE_FEATURES
#include "DuelLearning/Capture.h"
#endif

// No application DLL search path changes affect Unity or the desktop launcher.
struct Backend {
    HMODULE gg, ll;
#define BIND(lib, name) decltype(&::name) name = symbol<decltype(&::name)>(lib, #name)
    BIND(gg, ggml_backend_load_all_from_path);
    BIND(gg, ggml_backend_load);
    BIND(gg, ggml_backend_dev_by_type);
    BIND(ll, llama_backend_init);
    BIND(ll, llama_backend_free);
    BIND(ll, llama_model_default_params);
    BIND(ll, llama_context_default_params);
    BIND(ll, llama_model_load_from_file);
    BIND(ll, llama_model_get_vocab);
    BIND(ll, llama_adapter_lora_init);
    BIND(ll, llama_adapter_lora_free);
    BIND(ll, llama_set_adapters_lora);
    BIND(ll, llama_init_from_model);
    BIND(ll, llama_free);
    BIND(ll, llama_model_free);
    BIND(ll, llama_tokenize);
    BIND(ll, llama_get_memory);
    BIND(ll, llama_memory_seq_rm);
    BIND(ll, llama_memory_clear);
    BIND(ll, llama_batch_get_one);
    BIND(ll, llama_decode);
    BIND(ll, llama_get_logits_ith);
    BIND(ll, llama_vocab_eot);
    BIND(ll, llama_vocab_eos);
    BIND(ll, llama_token_to_piece);
    BIND(ll, llama_vocab_is_eog);
#undef BIND
    llama_model *model = nullptr;
    llama_context *ctx = nullptr;
    llama_adapter_lora *adapter = nullptr;
#ifdef DUEL_CAPTURE_FEATURES
    TrainingCapture capture;
#endif
    const llama_vocab *vocab = nullptr;
    bool gpu = false;
    vector<llama_token> history;
    static constexpr int capacity = 1024;
    static constexpr int reserve = 64;

    Backend(const path &lib, const path &file, bool cpu, const path &extra) :
        gg(module(lib / L"ggml.dll")), ll(module(lib / L"libllama.dll"))
#ifdef DUEL_CAPTURE_FEATURES
        , capture(lib, extra)
#endif
    {
        ggml_backend_load_all_from_path(lib.u8string().c_str());
        if (!cpu) {
            auto vk = lib / L"vulkan" / L"ggml-vulkan.dll";
            if (filesystem::is_regular_file(vk)) ggml_backend_load(vk.u8string().c_str());
            gpu = ggml_backend_dev_by_type(GGML_BACKEND_DEVICE_TYPE_GPU) != nullptr;
        }
        llama_backend_init();
        auto mp = llama_model_default_params();
        mp.n_gpu_layers = gpu ? 999 : 0;
        model = llama_model_load_from_file(file.u8string().c_str(), mp);
        if (!model) throw runtime_error("GGUF load failed");
        auto cp = llama_context_default_params();
        cp.n_ctx = capacity;
        cp.n_batch = capacity;
        cp.n_ubatch = 512;
        cp.n_threads = 4;
        cp.n_threads_batch = 4;
        cp.offload_kqv = gpu;
#ifdef DUEL_CAPTURE_FEATURES
        cp.cb_eval = TrainingCapture::collect;
        cp.cb_eval_user_data = &capture;
#endif
        ctx = llama_init_from_model(model, cp);
        if (!ctx) throw runtime_error("context creation failed");
#ifndef DUEL_CAPTURE_FEATURES
        if (!extra.empty()) {
            adapter = llama_adapter_lora_init(model, extra.u8string().c_str());
            float scale = 1.f;
            if (!adapter || llama_set_adapters_lora(ctx, &adapter, 1, &scale) != 0)
                throw runtime_error("LoRA adapter unavailable");
        }
#endif
        vocab = llama_model_get_vocab(model);
        if (!vocab) throw runtime_error("vocab unavailable");
    }
    ~Backend() {
        if (ctx) llama_free(ctx);
        if (adapter) llama_adapter_lora_free(adapter);
        if (model) llama_model_free(model);
        llama_backend_free();
    }

    void reset() {
        history.clear();
        llama_memory_clear(llama_get_memory(ctx), true);
    }

    void append(string &output, llama_token token) const {
        char piece[256];
        int size = llama_token_to_piece(vocab, token, piece, sizeof(piece), 0, false);
        if (size <= 0) throw runtime_error("invalid token");
        output.append(piece, static_cast<size_t>(size));
    }

    void generate(const vector<string> &parts) {
        auto begin = Clock::now();
        if (parts.size() < 5 || parts.size() > 32 || parts[0].size() > 10 ||
            parts[0].find_first_not_of("0123456789") != string::npos)
            throw runtime_error("bad choices");
        const string prompt = "<|im_start|>system\n" + parts[1] +
            "<|im_end|>\n<|im_start|>user\n" + parts[2] +
            "<|im_end|>\n<|im_start|>assistant\n";
        vector<llama_token> tokens(capacity);
        int n = llama_tokenize(vocab, prompt.data(), static_cast<int>(prompt.size()),
            tokens.data(), capacity, false, true);
        if (n <= 0 || n > capacity - reserve) throw runtime_error("context overflow");
        tokens.resize(n);
        // Compile each allowed string into a path of actual Qwen tokens.
        // The model still decodes each step, including the closing quote. Only
        // token IDs reachable from the current prefix need to be scored.
        vector<vector<llama_token>> paths;
        auto stop = llama_vocab_eot(vocab);
        if (stop < 0) stop = llama_vocab_eos(vocab);
        if (stop < 0 || !llama_vocab_is_eog(vocab, stop)) throw runtime_error("invalid end token");
        for (size_t i = 3; i < parts.size(); ++i) {
            auto &s = parts[i];
            if (s.empty() || s.size() > 256 || s.find_first_of("\"\\<>\n\r") != string::npos)
                throw runtime_error("invalid label");
            auto quoted = "\"" + s + "\"";
            vector<llama_token> row(reserve);
            int size = llama_tokenize(vocab, quoted.data(), static_cast<int>(quoted.size()),
                row.data(), reserve - 1, false, false);
            if (size <= 0) throw runtime_error("option too long");
            row.resize(size);
            row.push_back(stop);
            paths.push_back(move(row));
        }
        // Only the verified common prefix survives. Always decode the final
        // prompt token so a repeated prompt cannot read yesterday's logits.
        int shared = 0;
        while (shared < n - 1 && static_cast<size_t>(shared) < history.size() &&
               history[shared] == tokens[shared]) ++shared;
        if (!llama_memory_seq_rm(llama_get_memory(ctx), 0, shared, -1)) {
            reset();
            shared = 0;
        }
        // Include the common opening of the constrained answer in the same
        // causal pass as the prompt. In particular a JSON quote alone doesn't
        // need a separate pass over every layer. Never cross a branch or EOS.
        // The next request may reuse only prompt tokens, never this output.
        string output;
        int prefix = 0;
        while (prefix < reserve) {
            auto token = paths.front().at(prefix);
            if (llama_vocab_is_eog(vocab, token) ||
                !all_of(paths.begin(), paths.end(), [&](const auto &row) {
                    return prefix < static_cast<int>(row.size()) && row[prefix] == token;
                })) break;
            tokens.push_back(token);
            append(output, token);
            ++prefix;
        }
        if (llama_decode(ctx, llama_batch_get_one(tokens.data() + shared, n + prefix - shared)))
            throw runtime_error("prompt decode failed");
        history.assign(tokens.begin(), tokens.begin() + n);
        int prefill = elapsed(begin);
        for (int i = prefix + 1; i <= reserve; ++i) {
            auto *logits = llama_get_logits_ith(ctx, -1);
            if (!logits || paths.empty()) throw runtime_error("logits unavailable");
            llama_token token = -1;
            for (const auto &choice : paths) {
                auto candidate = choice.at(i - 1);
                if (!isfinite(logits[candidate])) throw runtime_error("invalid logit");
                if (token < 0 || logits[candidate] > logits[token] ||
                    (logits[candidate] == logits[token] && candidate < token))
                    token = candidate;
            }
#ifdef DUEL_CAPTURE_FEATURES
            // Teacher forcing exists only in the offline extractor. The normal
            // inference binary chooses every free branch from the current logits.
            capture.record(stoul(parts[0]), i - 1, paths, logits);
            token = paths.front()[i - 1];
#endif
            paths.erase(remove_if(paths.begin(), paths.end(),
                [&](const auto &path) { return path[i - 1] != token; }), paths.end());
            if (llama_vocab_is_eog(vocab, token)) {
                bool legal = false;
                for (size_t j = 3; j < parts.size(); ++j)
                    if (output == "\"" + parts[j] + "\"") legal = true;
                if (!legal) throw runtime_error("invalid completed text");
                const int total = elapsed(begin);
                cout << parts[0] << "\tstop\t" << n << '\t' << i << '\t' << shared
                     << '\t' << prefill << '\t' << total - prefill << '\t' << output << endl;
                return;
            }
            // Where every surviving path shares its next tokens, the mask gives
            // those tokens a single legal successor. Decode that common stretch
            // in one causal batch. Stop before the next choice or the end token,
            // so all branching decisions still read the current turn's logits.
            auto *first = paths.front().data() + i - 1;
            int count = 1;
            while (i - 1 + count < static_cast<int>(paths.front().size())) {
                auto next = first[count];
                if (llama_vocab_is_eog(vocab, next)) break;
                if (!all_of(paths.begin(), paths.end(), [&](const auto &row) {
                    auto pos = static_cast<size_t>(i - 1 + count);
                    return pos < row.size() && row[pos] == next;
                })) break;
                ++count;
            }
            auto batch = llama_batch_get_one(first, count);
            if (llama_decode(ctx, batch))
                throw runtime_error("output decode failed");
            for (int j = 0; j < count; ++j) append(output, first[j]);
            i += count - 1;
        }
        throw runtime_error("stop missing");
    }
};

void run(const path &lib, const path &model, bool cpu, const path &extra) {
    auto begin = Clock::now();
    Backend engine(lib, model, cpu, extra);
    cout << "DW1\t" << (engine.gpu ? "vulkan" : "cpu") << '\t' << elapsed(begin) << endl;
    string line;
    while (getline(cin, line)) {
        if (line == "quit") break;
        if (line.size() > 16384) throw runtime_error("input too long");
        vector<string> fields;
        size_t p = 0;
        for (;;) {
            auto end = line.find('\t', p);
            fields.push_back(line.substr(p, end - p));
            if (end == string::npos) break;
            p = end + 1;
        }
        try {
            engine.generate(fields);
        } catch (const exception &e) {
            engine.reset();
            cout << "error\t" << e.what() << endl;
        }
    }
}
} // namespace

int wmain(int argc, wchar_t **argv) {
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    if ((argc != 4 && argc != 5) || !SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_DEFAULT_DIRS)) return 2;
    try {
        path lib = filesystem::absolute(argv[1]);
        if (!AddDllDirectory(lib.c_str())) return 3;
        auto vk = lib / L"vulkan";
        if (filesystem::exists(vk)) AddDllDirectory(vk.c_str());
        run(lib, filesystem::absolute(argv[2]), wstring(argv[3]) == L"cpu",
            argc == 5 ? filesystem::absolute(argv[4]) : path{});
        return 0;
    } catch (const exception &e) {
        cerr << "DuelInference: " << e.what() << endl;
        return 1;
    }
}
