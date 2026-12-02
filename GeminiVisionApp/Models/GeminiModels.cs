using System.Text.Json.Serialization;

namespace GeminiVisionApp.Models;

public class ImageInput
{
    public byte[] ImageBytes { get; set; } = Array.Empty<byte>();
    public string MimeType { get; set; } = "image/png";
    public string FileName { get; set; } = string.Empty;
}

public class ImageAnalysisRequest
{
    public string Prompt { get; set; } = "Опиши подробно какво се вижда на това изображение на български език.";
    public string ModelName { get; set; } = "gemini-2.5-flash";
    public byte[] ImageBytes { get; set; } = Array.Empty<byte>();
    public string MimeType { get; set; } = "image/png";
    public string FileName { get; set; } = string.Empty;

    public List<ImageInput> AdditionalImages { get; set; } = new();
}

public class ImageAnalysisResult
{
    public bool Success { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ModelUsed { get; set; } = string.Empty;
    public string PromptUsed { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public int ImageSizeBytes { get; set; }
    public string MimeType { get; set; } = string.Empty;

    public int? HttpStatusCode { get; set; }

    public int ImageCount { get; set; } = 1;

    public List<DetectedObject>? DetectedObjects { get; set; }

    public int WordCount { get; set; }
    public int CharacterCount { get; set; }

    public string? FallbackFrom { get; set; }

    public string? FallbackReason { get; set; }
}

public class GenerationConfig
{
    [JsonPropertyName("responseMimeType")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResponseMimeType { get; set; }

    [JsonPropertyName("responseSchema")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? ResponseSchema { get; set; }

    [JsonPropertyName("temperature")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Temperature { get; set; }

    [JsonPropertyName("maxOutputTokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxOutputTokens { get; set; }

    [JsonPropertyName("thinkingConfig")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object>? ThinkingConfig { get; set; }

    [JsonIgnore]
    public bool IsJson => string.Equals(ResponseMimeType, "application/json", StringComparison.OrdinalIgnoreCase);

    public static GenerationConfig ForObjectDetection() => new()
    {
        ResponseMimeType = "application/json",
        ResponseSchema = new Dictionary<string, object>
        {
            ["type"] = "ARRAY",
            ["items"] = new Dictionary<string, object>
            {
                ["type"] = "OBJECT",
                ["properties"] = new Dictionary<string, object>
                {
                    ["name"] = new Dictionary<string, object> { ["type"] = "STRING", ["description"] = "Име на обекта на български" },
                    ["category"] = new Dictionary<string, object> { ["type"] = "STRING", ["description"] = "Категория: човек, животно, превозно средство, фигура, текст, предмет и т.н." },
                    ["count"] = new Dictionary<string, object> { ["type"] = "INTEGER", ["description"] = "Брой срещания в изображението" },
                    ["color"] = new Dictionary<string, object> { ["type"] = "STRING", ["description"] = "Основен цвят" },
                    ["location"] = new Dictionary<string, object> { ["type"] = "STRING", ["description"] = "Местоположение в кадъра (горе вляво, център...)" },
                    ["confidence"] = new Dictionary<string, object> { ["type"] = "NUMBER", ["description"] = "Увереност от 0 до 1" }
                },
                ["required"] = new[] { "name", "category", "count", "confidence" }
            }
        }
    };
}

public class DetectedObject
{
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int Count { get; set; }
    public string? Color { get; set; }
    public string? Location { get; set; }
    public double Confidence { get; set; }
}

public class ModelComparisonResult
{
    public string PromptUsed { get; set; } = string.Empty;
    public List<ImageAnalysisResult> Results { get; set; } = new();
    public string? FastestModel { get; set; }
    public string? MostDetailedModel { get; set; }
}

public class GeminiOptions
{
    public const string SectionName = "Gemini";
    public string ApiKey { get; set; } = string.Empty;
    public string DefaultModel { get; set; } = "gemini-2.5-flash";
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta/models";

    public List<string> ComparisonModels { get; set; } = new();

    public Dictionary<string, string> ModelFallbacks { get; set; } = new();

    public int MaxOutputTokens { get; set; } = 8192;

    public string FlashThinkingLevel { get; set; } = "low";

    public int RequestTimeoutSeconds { get; set; } = 60;
}
