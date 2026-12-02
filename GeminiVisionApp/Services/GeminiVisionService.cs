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

        if (generationConfig != null)
        {
            payload["generationConfig"] = generationConfig;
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
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(endpointUrl, content, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            stopwatch.Stop();
            result.ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Gemini API върна грешка {StatusCode}: {Body}", response.StatusCode, responseBody);
                result.Success = false;
                result.HttpStatusCode = (int)response.StatusCode;
                result.ErrorMessage = $"Грешка от Gemini API ({(int)response.StatusCode}): {ExtractApiError(responseBody)}";
                return result;
            }

            var extractedText = ExtractTextFromResponse(responseBody);
            if (string.IsNullOrWhiteSpace(extractedText))
            {
                result.Success = false;
                result.ErrorMessage = "Моделът не върна текстово описание в отговора.";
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

            if (!result.Success && result.HttpStatusCode == 404 &&
                TryGetFallback(model, out var fallback))
            {
                _logger.LogWarning("Модел {Model} е недостъпен (404). Използва се резервен модел {Fallback}.", model, fallback);
                var fallbackResult = await AnalyzeImageAsync(CloneForModel(request, fallback), null, cancellationToken);
                fallbackResult.FallbackFrom = model;
                result = fallbackResult;
            }

            comparison.Results.Add(result);
        }

        var successful = comparison.Results.Where(r => r.Success).ToList();
        comparison.PromptUsed = comparison.Results.FirstOrDefault()?.PromptUsed ?? request.Prompt;
        comparison.FastestModel = successful.OrderBy(r => r.ElapsedMilliseconds).FirstOrDefault()?.ModelUsed;
        comparison.MostDetailedModel = successful.OrderByDescending(r => r.WordCount).FirstOrDefault()?.ModelUsed;

        return comparison;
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
