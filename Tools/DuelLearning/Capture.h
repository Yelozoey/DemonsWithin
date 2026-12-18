// Enabled only in the local dataset extractor. The game worker never reads labels.
struct TrainingCapture {
    decltype(&::ggml_backend_tensor_get) copy;
    std::ofstream file;
    std::vector<float> activation, residual;
    bool diagnose = true;

    explicit TrainingCapture(const path &lib, const path &target) :
        copy(symbol<decltype(copy)>(module(lib / L"ggml-base.dll"), "ggml_backend_tensor_get")),
        file(target, std::ios::binary | std::ios::trunc) {
        if (!file) throw std::runtime_error("cannot create training cache");
    }
    static bool collect(ggml_tensor *tensor, bool ask, void *data) {
        auto &self = *static_cast<TrainingCapture *>(data);
        if (ask && self.diagnose && (std::strstr(tensor->name,"-27") || std::strstr(tensor->name,"result_")))
            std::cerr << "trace " << tensor->name << " " << tensor->ne[0] << " " << tensor->ne[1]
                      << " " << int(tensor->type) << std::endl;
        bool x = std::strcmp(tensor->name, "ffn_swiglu-27") == 0;
        bool y = std::strcmp(tensor->name, "l_out-27") == 0;
        if (ask) return x || y;
        if (!x && !y) return true;
        if (tensor->type != GGML_TYPE_F32 || tensor->ne[0] != (x ? 8960 : 1536) ||
            tensor->ne[1] < 1 || tensor->nb[0] != sizeof(float)) return false;
        auto &row = x ? self.activation : self.residual;
        row.resize(tensor->ne[0]);
        self.copy(tensor, row.data(), (tensor->ne[1]-1)*tensor->nb[1], row.size()*sizeof(float));
        return true;
    }

    template<class T> void write(const T *data, size_t count) {
        file.write(reinterpret_cast<const char *>(data), count*sizeof(T));
        if (!file) throw std::runtime_error("training cache write failed");
    }

    void record(uint32_t id, int pos, const std::vector<std::vector<llama_token>> &paths, const float *logits) {
        diagnose = false;
        std::vector<llama_token> alternatives;
        for (const auto &path : paths) {
            const auto token = path.at(pos);
            if (std::find(alternatives.begin(), alternatives.end(), token) == alternatives.end())
                alternatives.push_back(token);
        }
        if (alternatives.size() < 2) return;
        if (activation.size() != 8960 || residual.size() != 1536)
            throw std::runtime_error("missing final-layer features");
        uint32_t h[] = { id, uint32_t(pos), uint32_t(alternatives.size()) };
        write(h, 3);
        write(alternatives.data(), alternatives.size());
        for (auto token : alternatives) write(&logits[token], 1);
        write(activation.data(), activation.size());
        write(residual.data(), residual.size());
        file.flush();
    }
};
