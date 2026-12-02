using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GeminiVisionApp.Models;
using Microsoft.Extensions.Options;

namespace GeminiVisionApp.Services;

public class GeminiVisionService : IGeminiVisionService
{
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _options;
    private readonly ILogger<GeminiVisionService> _logger;

    private static readonly HashSet<string> SupportedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/jpg",
        "image/webp",
        "image/gif"
    };

    private const int MaxRetries = 2;

    private const int MaxTimeoutRetries = 0;

    private static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions ParseJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public GeminiVisionService(
        HttpClient httpClient,
        IOptions<GeminiOptions> options,
        ILogger<GeminiVisionService> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ImageAnalysisResult> AnalyzeImageAsync(
        ImageAnalysisRequest request,
        GenerationConfig? generationConfig = null,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var originalModel = string.IsNullOrWhiteSpace(request.ModelName) ? _options.DefaultModel : request.ModelName.Trim();
        var result = await AnalyzeCoreAsync(request, generationConfig, cancellationToken);
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { result.ModelUsed };
        var firstError = result.Success ? null : result.ErrorMessage;

        while (!result.Success &&
               result.HttpStatusCode is 404 or 429 or 503 or 504 &&
               TryGetFallback(result.ModelUsed, out var fallback) &&
               tried.Add(fallback))
        {
            _logger.LogWarning("Модел {Model} върна {Code}. Използва се резервен модел {Fallback}.",
                result.ModelUsed, result.HttpStatusCode, fallback);

            result = await AnalyzeCoreAsync(CloneForModel(request, fallback), generationConfig, cancellationToken);
        }

        if (!string.IsNullOrEmpty(result.ModelUsed) &&
            !string.Equals(result.ModelUsed, originalModel, StringComparison.OrdinalIgnoreCase))
        {
            result.FallbackFrom = originalModel;
            result.FallbackReason = firstError;
        }

        return result;
    }

    private async Task<ImageAnalysisResult> AnalyzeCoreAsync(
        ImageAnalysisRequest request,
        GenerationConfig? generationConfig,
        CancellationToken cancellationToken)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var stopwatch = Stopwatch.StartNew();

        var allImages = new List<ImageInput>
        {
            new() { ImageBytes = request.ImageBytes ?? Array.Empty<byte>(), MimeType = request.MimeType, FileName = request.FileName }
        };
        allImages.AddRange(request.AdditionalImages ?? new List<ImageInput>());

        for (var i = 0; i < allImages.Count; i++)
        {
            var prefix = allImages.Count > 1 ? $"Изображение {i + 1}: " : string.Empty;
            var img = allImages[i];

            if (img.ImageBytes == null || img.ImageBytes.Length == 0)
            {
                return new ImageAnalysisResult
                {
                    Success = false,
                    ImageCount = allImages.Count,
                    ErrorMessage = prefix + "Липсват данни за изображението (празен файл)."
                };
            }

            var mt = string.IsNullOrWhiteSpace(img.MimeType) ? "image/png" : img.MimeType.Trim();
            if (!SupportedMimeTypes.Contains(mt))
            {
                return new ImageAnalysisResult
                {
                    Success = false,
                    ImageCount = allImages.Count,
                    ErrorMessage = prefix + $"Неподдържан формат на изображението: {mt}. Поддържани са PNG, JPEG, WEBP и GIF."
                };
            }

            img.MimeType = mt.Equals("image/jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : mt;
        }

        var mimeType = allImages[0].MimeType;
        var totalSize = allImages.Sum(x => x.ImageBytes.Length);

        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Не е конфигуриран Gemini API ключ."
            };
        }

        var model = string.IsNullOrWhiteSpace(request.ModelName)
            ? _options.DefaultModel
            : request.ModelName.Trim();

        var prompt = string.IsNullOrWhiteSpace(request.Prompt)
            ? "Опиши подробно какво се вижда на това изображение на български език."
            : request.Prompt.Trim();

        var parts = new List<object> { new { text = prompt } };
        for (var i = 0; i < allImages.Count; i++)
        {
            if (allImages.Count > 1)
            {
                parts.Add(new { text = $"Изображение {i + 1}:" });
            }

            parts.Add(new
            {
                inline_data = new
                {
                    mime_type = allImages[i].MimeType,
                    data = Convert.ToBase64String(allImages[i].ImageBytes)
                }
            });
        }

        var payload = new Dictionary<string, object>
        {
            ["contents"] = new[] { new { parts } }
        };

        var effectiveConfig = BuildEffectiveConfig(generationConfig, model);
        if (effectiveConfig != null)
        {
            payload["generationConfig"] = effectiveConfig;
        }

        var jsonPayload = JsonSerializer.Serialize(payload, PayloadJsonOptions);
        var baseUrl = _options.BaseUrl.TrimEnd('/');
        var endpointUrl = $"{baseUrl}/{model}:generateContent?key={Uri.EscapeDataString(_options.ApiKey)}";

        var result = new ImageAnalysisResult
        {
            ModelUsed = model,
            PromptUsed = prompt,
            MimeType = mimeType,
            ImageSizeBytes = totalSize,
            ImageCount = allImages.Count
        };

        try
        {
            HttpResponseMessage? lastResponse = null;
            string responseBody = string.Empty;
            var attemptTimeout = TimeSpan.FromSeconds(Math.Max(10, _options.RequestTimeoutSeconds));
            for (var attempt = 1; ; attempt++)
            {
                lastResponse?.Dispose();
                lastResponse = null;
                stopwatch.Restart();

                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptCts.CancelAfter(attemptTimeout);
                try
                {
                    using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                    lastResponse = await _httpClient.PostAsync(endpointUrl, content, attemptCts.Token);
                    responseBody = await lastResponse.Content.ReadAsStringAsync(attemptCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    stopwatch.Stop();
                    _logger.LogWarning("{Model} не отговори за {Seconds} s (опит {Attempt}).", model, attemptTimeout.TotalSeconds, attempt);
                    if (attempt <= MaxTimeoutRetries)
                    {
                        continue;
                    }

                    result.Success = false;
                    result.HttpStatusCode = 504;
                    result.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
                    result.ErrorMessage = $"Моделът {model} не отговори за {attemptTimeout.TotalSeconds:0} секунди (претоварен е). Опитайте отново по-късно или с друг модел.";
                    return result;
                }
                stopwatch.Stop();

                var code = (int)lastResponse!.StatusCode;
                var quotaExhausted = code == 429 &&
                    (responseBody.Contains("limit: 0", StringComparison.Ordinal) ||
                     responseBody.Contains("per day", StringComparison.OrdinalIgnoreCase));
                if ((code == 503 || code == 429) && !quotaExhausted && attempt <= MaxRetries)
                {
                    _logger.LogWarning("Gemini върна {Code} за {Model}. Повторен опит {Attempt}/{Max}...", code, model, attempt, MaxRetries);
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
                    continue;
                }
                break;
            }

            using var response = lastResponse!;
            result.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Gemini API върна грешка {StatusCode}: {Body}", response.StatusCode, responseBody);
                result.Success = false;
                result.HttpStatusCode = (int)response.StatusCode;
                result.ErrorMessage = (int)response.StatusCode != 429
                    ? $"Грешка от Gemini API ({(int)response.StatusCode}): {ExtractApiError(responseBody)}"
                    : responseBody.Contains("limit: 0", StringComparison.Ordinal)
                        ? $"Моделът {model} не е достъпен в безплатния план на Gemini API (квота 0)."
                        : responseBody.Contains("per day", StringComparison.OrdinalIgnoreCase)
                            ? $"Дневната безплатна квота за {model} е изчерпана. Изберете друг модел или опитайте утре."
                            : $"Твърде много заявки към {model}. Изчакайте минута и опитайте отново.";
                return result;
            }

            var extractedText = ExtractTextFromResponse(responseBody);
            if (string.IsNullOrWhiteSpace(extractedText))
            {
                result.Success = false;
                result.ErrorMessage = "Моделът не върна текстово описание в отговора.";
                return result;
            }

            if (GetFinishReason(responseBody) == "MAX_TOKENS" && generationConfig?.IsJson == true)
            {
                result.Success = false;
                result.ErrorMessage = "Моделът достигна лимита на токените, преди да завърши JSON-а. Опитайте с по-проста снимка или по-кратък промпт.";
                return result;
            }

            result.Success = true;
            result.Description = extractedText;
            result.CharacterCount = extractedText.Length;
            result.WordCount = CountWords(extractedText);

            if (generationConfig?.IsJson == true)
            {
                ApplyStructuredJson(result, extractedText);
            }

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Изключение при комуникация с Gemini API.");
            result.Success = false;
            result.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
            result.ErrorMessage = $"Грешка при свързване с Gemini API: {ex.Message}";
            return result;
        }
    }

    public async Task<ModelComparisonResult> CompareModelsAsync(
        ImageAnalysisRequest request,
        IEnumerable<string>? models = null,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var modelList = (models ?? Enumerable.Empty<string>())
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (modelList.Count == 0)
        {
            modelList = _options.ComparisonModels.Count > 0
                ? _options.ComparisonModels.ToList()
                : new List<string> { "gemini-2.5-flash", "gemini-2.5-pro" };
        }

        var comparison = new ModelComparisonResult();

        foreach (var model in modelList)
        {
            var result = await AnalyzeImageAsync(CloneForModel(request, model), null, cancellationToken);
            comparison.Results.Add(result);
        }

        var successful = comparison.Results.Where(r => r.Success).ToList();
        comparison.PromptUsed = comparison.Results.FirstOrDefault()?.PromptUsed ?? request.Prompt;
        comparison.FastestModel = successful.OrderBy(r => r.ElapsedMilliseconds).FirstOrDefault()?.ModelUsed;
        comparison.MostDetailedModel = successful.OrderByDescending(r => r.WordCount).FirstOrDefault()?.ModelUsed;

        return comparison;
    }

    private GenerationConfig? BuildEffectiveConfig(GenerationConfig? source, string model)
    {
        var config = new GenerationConfig
        {
            ResponseMimeType = source?.ResponseMimeType,
            ResponseSchema = source?.ResponseSchema,
            Temperature = source?.Temperature,
            MaxOutputTokens = source?.MaxOutputTokens ?? (_options.MaxOutputTokens > 0 ? _options.MaxOutputTokens : null),
            ThinkingConfig = source?.ThinkingConfig
        };

        var isGemini3Flash = model.StartsWith("gemini-3", StringComparison.OrdinalIgnoreCase) &&
                             model.Contains("flash", StringComparison.OrdinalIgnoreCase);
        if (config.ThinkingConfig == null && isGemini3Flash && !string.IsNullOrWhiteSpace(_options.FlashThinkingLevel))
        {
            config.ThinkingConfig = new Dictionary<string, object> { ["thinkingLevel"] = _options.FlashThinkingLevel };
        }

        var isEmpty = config.ResponseMimeType == null && config.ResponseSchema == null && config.Temperature == null &&
                      config.MaxOutputTokens == null && config.ThinkingConfig == null;
        return isEmpty ? null : config;
    }

    private bool TryGetFallback(string model, out string fallback)
    {
        if (_options.ModelFallbacks.TryGetValue(model, out var configured) && !string.IsNullOrWhiteSpace(configured))
        {
            fallback = configured;
            return true;
        }

        fallback = string.Empty;
        return false;
    }

    private static ImageAnalysisRequest CloneForModel(ImageAnalysisRequest source, string model) => new()
    {
        Prompt = source.Prompt,
        ModelName = model,
        ImageBytes = source.ImageBytes,
        MimeType = source.MimeType,
        FileName = source.FileName,
        AdditionalImages = source.AdditionalImages
            .Select(i => new ImageInput { ImageBytes = i.ImageBytes, MimeType = i.MimeType, FileName = i.FileName })
            .ToList()
    };

    private static void ApplyStructuredJson(ImageAnalysisResult result, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(StripCodeFences(json));
            var root = doc.RootElement;

            JsonElement? array = root.ValueKind == JsonValueKind.Array ? root : null;
            if (array == null && root.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        array = prop.Value;
                        break;
                    }
                }
            }

            if (array != null)
            {
                result.DetectedObjects = array.Value.Deserialize<List<DetectedObject>>(ParseJsonOptions) ?? new();
            }

            result.Description = JsonSerializer.Serialize(root, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }
        catch (JsonException ex)
        {
            result.Success = false;
            result.ErrorMessage = $"Моделът не върна валиден JSON: {ex.Message}";
        }
    }

    private static string StripCodeFences(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("```"))
        {
            var firstNewLine = t.IndexOf('\n');
            var lastFence = t.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewLine > 0 && lastFence > firstNewLine)
            {
                t = t.Substring(firstNewLine + 1, lastFence - firstNewLine - 1).Trim();
            }
        }
        return t;
    }

    private static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static string ExtractTextFromResponse(string jsonResponse)
    {
        if (string.IsNullOrWhiteSpace(jsonResponse))
            return string.Empty;

        using var doc = JsonDocument.Parse(jsonResponse);
        var root = doc.RootElement;

        if (root.TryGetProperty("candidates", out var candidates) &&
            candidates.ValueKind == JsonValueKind.Array &&
            candidates.GetArrayLength() > 0)
        {
            var firstCandidate = candidates[0];
            if (firstCandidate.TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts) &&
                parts.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("thought", out var thought) &&
                        thought.ValueKind == JsonValueKind.True)
                    {
                        continue;
                    }

                    if (part.TryGetProperty("text", out var textProp) &&
                        textProp.ValueKind == JsonValueKind.String)
                    {
                        sb.AppendLine(textProp.GetString());
                    }
                }
                return sb.ToString().Trim();
            }
        }

        return string.Empty;
    }

    private static string? GetFinishReason(string jsonResponse)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonResponse);
            if (doc.RootElement.TryGetProperty("candidates", out var c) && c.ValueKind == JsonValueKind.Array &&
                c.GetArrayLength() > 0 && c[0].TryGetProperty("finishReason", out var fr))
            {
                return fr.GetString();
            }
        }
        catch
        {
        }
        return null;
    }

    private static string ExtractApiError(string jsonResponse)
    {
        if (string.IsNullOrWhiteSpace(jsonResponse))
            return "Празен отговор от сървъра.";

        try
        {
            using var doc = JsonDocument.Parse(jsonResponse);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return msg.GetString() ?? jsonResponse;
            }
        }
        catch
        {
        }

        return jsonResponse;
    }
}
