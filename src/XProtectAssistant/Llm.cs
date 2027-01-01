using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.ML.OnnxRuntimeGenAI;

namespace XProtectAssistant;

public sealed record ChatMessage(string Role, string Content);

public interface ILlm
{
    string Name { get; }
    string ModelLabel { get; }
    bool Configured { get; }
    string Status => "ready";
    Task<JsonObject> AskAsync(IReadOnlyList<ChatMessage> messages, string system, CancellationToken ct = default);
}

public static class LlmFactory
{
    public static ILlm Create(Settings s, HttpClient http, ModelStore? models = null) => s.Provider switch
    {
        "anthropic" => new AnthropicLlm(s, http),
        "openai" => new OpenAiLlm(s, http),
        _ => new LocalLlm(s, models ?? new ModelStore(s)),
    };
}

/// <summary>The AI that the settings name now, so choosing another one needs no restart.</summary>
public sealed class CurrentLlm(Settings s, HttpClient http, ModelStore models) : ILlm
{
    private readonly ILlm _anthropic = new AnthropicLlm(s, http), _openAi = new OpenAiLlm(s, http);
    public LocalLlm Local { get; } = new(s, models);
    private ILlm Now => s.Provider switch { "anthropic" => _anthropic, "openai" => _openAi, _ => Local };
    public string Name => Now.Name;
    public string ModelLabel => Now.ModelLabel;
    public bool Configured => Now.Configured;
    public string Status => Now.Status;
    public Task<JsonObject> AskAsync(IReadOnlyList<ChatMessage> messages, string system, CancellationToken ct = default) => Now.AskAsync(messages, system, ct);
}

internal static class Http
{
    public static async Task<JsonObject> PostJson(HttpClient http, HttpRequestMessage req, CancellationToken ct)
    {
        using var resp = await http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var detail = text;
            try { detail = JsonNode.Parse(text)?["error"]?["message"]?.GetValue<string>() ?? text; } catch (Exception) { }
            throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}: {(detail.Length > 400 ? detail[..400] : detail)}");
        }
        return JsonNode.Parse(text)!.AsObject();
    }

    /// <summary>The models an API key may use. Costs nothing, so it is also the check of the key and the address.</summary>
    public static async Task<List<string>> ListModels(Settings s, HttpClient http, string provider, CancellationToken ct)
    {
        HttpRequestMessage req;
        if (provider == "anthropic")
        {
            req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/v1/models?limit=1000");
            req.Headers.Add("x-api-key", s.AnthropicKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
        }
        else
        {
            req = new HttpRequestMessage(HttpMethod.Get, s.OpenAiBaseUrl + "/models");
            if (s.OpenAiKey.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.OpenAiKey);
        }
        using (req)
            return ((await PostJson(http, req, ct))["data"] as JsonArray ?? new JsonArray())
                .Select(m => ModelReply.Str(m?["id"])).Where(id => id.Length > 0).ToList();
    }

    public static JsonArray Messages(IEnumerable<ChatMessage> msgs, string? system = null)
    {
        var a = new JsonArray();
        if (system is not null) a.Add(new JsonObject { ["role"] = "system", ["content"] = system });
        foreach (var m in msgs) a.Add(new JsonObject { ["role"] = m.Role, ["content"] = m.Content });
        return a;
    }
}

public sealed class AnthropicLlm(Settings s, HttpClient http) : ILlm
{
    public string Name => "anthropic";
    public string ModelLabel => s.AnthropicModel;
    public bool Configured => s.AnthropicKey.Length > 0;

    public async Task<JsonObject> AskAsync(IReadOnlyList<ChatMessage> messages, string system, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["model"] = s.AnthropicModel, ["max_tokens"] = 4096, ["system"] = system,
            ["tools"] = new JsonArray(new JsonObject
            {
                ["name"] = "respond",
                ["description"] = "Return the explanation, PowerShell script and approval flag.",
                ["input_schema"] = ModelReply.Schema.DeepClone(),
            }),
            ["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = "respond" },
            ["messages"] = Http.Messages(messages),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("x-api-key", s.AnthropicKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        var resp = await Http.PostJson(http, req, ct);
        var text = new StringBuilder();
        foreach (var block in resp["content"]?.AsArray() ?? new JsonArray())
        {
            var type = block?["type"]?.GetValue<string>();
            if (type == "tool_use" && block?["input"] is JsonObject input) return (JsonObject)input.DeepClone();
            if (type == "text") text.Append(block?["text"]?.GetValue<string>());
        }
        return ModelReply.ParseLoose(text.ToString());
    }
}

public sealed class OpenAiLlm(Settings s, HttpClient http) : ILlm
{
    public string Name => "openai";
    public string ModelLabel => s.OpenAiModel;
    public bool Configured => s.OpenAiKey.Length > 0 || !s.OpenAiBaseUrl.Contains("api.openai.com", StringComparison.OrdinalIgnoreCase);

    public async Task<JsonObject> AskAsync(IReadOnlyList<ChatMessage> messages, string system, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["model"] = s.OpenAiModel,
            ["response_format"] = new JsonObject { ["type"] = "json_object" },
            ["messages"] = Http.Messages(messages, system),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, s.OpenAiBaseUrl + "/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (s.OpenAiKey.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.OpenAiKey);
        var resp = await Http.PostJson(http, req, ct);
        return ModelReply.ParseLoose(resp["choices"]?[0]?["message"]?["content"]?.GetValue<string>());
    }
}

/// <summary>The built-in model (see ModelStore), run in-process with ONNX Runtime GenAI: on the graphics card through
/// DirectML when there is one, otherwise on the processor. Nothing else to install.</summary>
public sealed class LocalLlm(Settings s, ModelStore models) : ILlm, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Model? _model;
    private Tokenizer? _tokenizer;
    private string _device = "";
    private string _loadError = "";
    private Task? _loading;

    public string Name => "local";
    public string ModelLabel
    {
        get
        {
            var path = models.ModelPath;
            var name = File.Exists(Path.Combine(path, "model_name.txt"))
                ? File.ReadAllText(Path.Combine(path, "model_name.txt")).Trim()
                : Configured ? Path.GetFileName(path.TrimEnd('\\', '/')) : "no model on this PC yet";
            return _device.Length > 0 ? $"{name} ({_device})" : name;
        }
    }
    public bool Configured => File.Exists(Path.Combine(models.ModelPath, "genai_config.json"));
    public string Status => _model is not null ? "ready" : _loadError.Length > 0 ? "error: " + _loadError : _loading is not null ? "loading" : "not loaded";

    /// <summary>Starts loading in the background so the first question does not wait for it.</summary>
    public Task WarmUpAsync() => _loading ??= Task.Run(Load);

    /// <summary>Loads the model again after another one was installed. A question being answered finishes first.</summary>
    public async Task ReloadAsync()
    {
        await (_loading ?? Task.CompletedTask);
        await _gate.WaitAsync();
        try
        {
            _tokenizer?.Dispose(); _model?.Dispose();
            _tokenizer = null; _model = null; _device = ""; _loadError = "";
            await (_loading = Task.Run(Load));
        }
        finally { _gate.Release(); }
    }

    /// <summary>Frees the memory when another AI was chosen. The next question to this one loads it again.</summary>
    public async Task UnloadAsync()
    {
        await (_loading ?? Task.CompletedTask);
        await _gate.WaitAsync();
        try
        {
            _tokenizer?.Dispose(); _model?.Dispose();
            _tokenizer = null; _model = null; _device = ""; _loadError = ""; _loading = null;
        }
        finally { _gate.Release(); }
    }

    /// <summary>The processor-only engine is loaded, and only a restart can change that for the graphics card's.</summary>
    public bool NeedsRestart => _preloaded && _cpuEngine && s.LocalDevice != "cpu" && DirectX12Ready();

    private void Load()
    {
        PreloadEngine(s.LocalDevice == "cpu");
        // The processor-only engine has no DirectML in it, so the graphics card is not an option with it.
        Load(_cpuEngine ? new[] { "cpu" } : s.LocalDevice switch { "cpu" => new[] { "cpu" }, "dml" => new[] { "dml" }, _ => new[] { "dml", "cpu" } });
    }

    private static bool _preloaded;
    private static bool _cpuEngine;
    private static IntPtr _genai;

    [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);

    /// <summary>The graphics-card engine (DirectML) needs D3D12GetInterface from Windows' d3d12.dll, which older
    /// Windows versions such as Windows Server 2019 do not have: the engine then cannot load at all.</summary>
    internal static bool DirectX12Ready()
    {
        if (!NativeLibrary.TryLoad("d3d12.dll", out var d3d12)) return false;
        return NativeLibrary.TryGetExport(d3d12, "D3D12GetInterface", out _);
    }

    /// <summary>Loads the app's own engine files by full path before the engine needs them. Newer Windows builds
    /// carry their own older onnxruntime.dll and DirectML.dll in System32; if Windows hands the engine that copy it
    /// fails with "DLL initialization routine failed" (0x8007045A). A DLL that is already loaded wins over any other
    /// copy, so loading ours first makes Windows use it.</summary>
    /// <remarks>Two engines ship with the app: the graphics-card one (DirectML, also runs on the processor) in the
    /// install folder, and a processor-only one in its cpu folder for Windows versions that lack DirectX 12's
    /// D3D12GetInterface (or when LOCAL_DEVICE=cpu). Both have the same file names, so the managed wrapper is pointed
    /// at the chosen one explicitly.</remarks>
    internal static void PreloadEngine(bool preferCpu = false)
    {
        if (_preloaded) return;
        _preloaded = true;
        // A missing DLL function must come back as an error, not as a Windows message box that blocks the app.
        SetErrorMode(0x0001 /* SEM_FAILCRITICALERRORS */ | 0x8000 /* SEM_NOOPENFILEERRORBOX */);
        var cpuDir = Path.Combine(AppContext.BaseDirectory, "cpu");
        var dx12 = DirectX12Ready();
        _cpuEngine = Directory.Exists(cpuDir) && (preferCpu || !dx12);
        if (!dx12) Console.WriteLine("[local] this Windows version lacks DirectX 12's D3D12GetInterface: using the processor-only engine");
        var dir = _cpuEngine ? cpuDir : AppContext.BaseDirectory;
        var dlls = _cpuEngine ? new[] { "onnxruntime_providers_shared.dll", "onnxruntime.dll", "onnxruntime-genai.dll" }
                              : new[] { "DirectML.dll", "onnxruntime.dll", "onnxruntime-genai.dll" };
        foreach (var dll in dlls)
        {
            var path = Path.Combine(dir, dll);
            if (!File.Exists(path)) continue;
            try
            {
                var handle = NativeLibrary.Load(path);
                if (dll == "onnxruntime-genai.dll") _genai = handle;
                Console.WriteLine($"[local] loaded {(_cpuEngine ? "cpu\\" : "")}{dll} {FileVersionInfo.GetVersionInfo(path).FileVersion}");
            }
            catch (Exception e) { Console.WriteLine($"[local] could not preload {dll}: {e.Message}"); }
        }
        // Send the wrapper's calls to the engine loaded above, not to a same-named file found elsewhere.
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(Model).Assembly, (name, _, _) =>
                _genai != IntPtr.Zero && name.StartsWith("onnxruntime-genai", StringComparison.OrdinalIgnoreCase) ? _genai : IntPtr.Zero);
        }
        catch (InvalidOperationException) { /* a resolver is already set */ }
    }

    private void Load(string[] order)
    {
        if (_model is not null || !Configured) return;
        PreloadEngine(s.LocalDevice == "cpu");
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        foreach (var device in order)
        {
            try
            {
                using var config = new Config(models.ModelPath);
                config.ClearProviders();
                if (device == "dml") config.AppendProvider("dml");
                var model = new Model(config);
                _tokenizer = new Tokenizer(model);
                _model = model;
                _device = device == "dml" ? "graphics card" : "processor";
                Console.WriteLine($"[local] model loaded on the {_device} in {sw.Elapsed.TotalSeconds:0} s");
                return;
            }
            catch (Exception e)
            {
                errors.Add($"{device}: {e.Message}");
                Console.WriteLine($"[local] could not load the model with {device}: {e.Message}");
            }
        }
        _loadError = string.Join("; ", errors);
        if (_loadError.Contains("0x8007045A") || _loadError.Contains("0x8007007E") || _loadError.Contains("Unable to load DLL"))
            _loadError += ". The AI engine's files could not start. Quit XProtect Assistant from the tray and start it from " +
                          "the Start menu; if that does not help, install the latest x64 Visual C++ Redistributable " +
                          "(https://aka.ms/vc14/vc_redist.x64.exe) and send the tray's Open log to the developer";
    }

    /// <summary>Qwen3 chat format with thinking switched off (an empty think block), so the reply is the JSON.</summary>
    public static string BuildPrompt(IReadOnlyList<ChatMessage> messages, string system)
    {
        var sb = new StringBuilder();
        sb.Append("<|im_start|>system\n").Append(system)
          .Append("\n\nReply with one JSON object only: {\"explanation\": string, \"powershell_code\": string, \"requires_approval\": boolean}.")
          .Append("<|im_end|>\n");
        foreach (var m in messages)
            sb.Append("<|im_start|>").Append(m.Role == "assistant" ? "assistant" : "user").Append('\n').Append(m.Content).Append("<|im_end|>\n");
        sb.Append("<|im_start|>assistant\n<think>\n\n</think>\n\n");
        return sb.ToString();
    }

    public async Task<JsonObject> AskAsync(IReadOnlyList<ChatMessage> messages, string system, CancellationToken ct = default)
    {
        if (!Configured)
            throw new BadReplyException(ModelStore.MissingHelp);
        await WarmUpAsync();
        if (_model is null || _tokenizer is null)
            throw new BadReplyException("The built-in model could not be loaded: " + _loadError +
                                        ". Under Settings > AI, choose the processor, or Claude or OpenAI.");
        await _gate.WaitAsync(ct);
        try
        {
            // The settings changed while this question waited
            if (_model is null || _tokenizer is null) await WarmUpAsync();
            if (_model is null || _tokenizer is null) throw new BadReplyException("The built-in model is not loaded. Ask again.");
            var prompt = BuildPrompt(messages, system);
            string text;
            try { text = await Task.Run(() => Generate(prompt, ct), ct); }
            catch (Exception e) when (e is not OperationCanceledException && _device == "graphics card" && s.LocalDevice == "auto")
            {
                // The graphics card can run out of memory (for example when another program holds a model on it).
                // Switch to the processor for the rest of this session and answer this question there.
                Console.WriteLine($"[local] the graphics card failed ({e.Message.Split('\n')[0]}); switching to the processor");
                _tokenizer?.Dispose(); _model?.Dispose();
                _tokenizer = null; _model = null; _device = "";
                await Task.Run(() => Load(new[] { "cpu" }), ct);
                if (_model is null) throw new BadReplyException("The built-in model failed on the graphics card and could not load on the processor: " + _loadError);
                text = await Task.Run(() => Generate(prompt, ct), ct);
            }
            return ModelReply.ParseLoose(text);
        }
        finally { _gate.Release(); }
    }

    private string Generate(string prompt, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var sequences = _tokenizer!.Encode(prompt);
        var promptTokens = sequences[0].Length;
        using var gp = new GeneratorParams(_model!);
        gp.SetSearchOption("max_length", promptTokens + s.LocalMaxTokens);
        gp.SetSearchOption("do_sample", false);
        var guided = false;
        try
        {
            // Constrains the reply to the JSON schema where the runtime supports it (SetGuidance in newer releases).
            var setGuidance = typeof(GeneratorParams).GetMethods().FirstOrDefault(m => m.Name == "SetGuidance");
            if (setGuidance is not null)
            {
                var args = setGuidance.GetParameters().Select((p, i) => i switch
                {
                    0 => (object?)"json_schema", 1 => ModelReply.Schema.ToJsonString(),
                    _ => p.HasDefaultValue ? p.DefaultValue : (p.ParameterType == typeof(bool) ? false : null),
                }).ToArray();
                setGuidance.Invoke(gp, args);
                guided = true;
            }
        }
        catch (Exception e) { Console.WriteLine("[local] JSON guidance not available: " + (e.InnerException ?? e).Message); }
        using var generator = new Generator(_model!, gp);
        // On the graphics card (DirectML) the whole prompt goes in at once: DirectML does not support adding it in
        // pieces ("continuous decoding"). On the processor it goes in pieces of 512 tokens, which keeps memory low.
        if (_device == "graphics card")
            generator.AppendTokenSequences(sequences);
        else
        {
            var tokens = sequences[0].ToArray();
            const int piece = 512;
            for (var i = 0; i < tokens.Length; i += piece)
            {
                ct.ThrowIfCancellationRequested();
                generator.AppendTokens(tokens.AsSpan(i, Math.Min(piece, tokens.Length - i)));
            }
        }
        using var stream = _tokenizer.CreateStream();
        var sb = new StringBuilder();
        var count = 0;
        while (!generator.IsDone())
        {
            ct.ThrowIfCancellationRequested();
            generator.GenerateNextToken();
            var seq = generator.GetSequence(0);
            sb.Append(stream.Decode(seq[^1]));
            count++;
        }
        Console.WriteLine($"[local] {_device}: prompt {promptTokens} tokens, reply {count} tokens in {sw.Elapsed.TotalSeconds:0} s" +
                          (guided ? " (schema)" : ""));
        return sb.ToString().Replace("<|im_end|>", "").Trim();
    }

    public void Dispose()
    {
        _tokenizer?.Dispose();
        _model?.Dispose();
    }
}
