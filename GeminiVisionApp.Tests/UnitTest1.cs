using System.Net;
using System.Text;
using GeminiVisionApp.Controllers;
using GeminiVisionApp.Models;
using GeminiVisionApp.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GeminiVisionApp.Tests;

public class GeminiVisionServiceTests
{
    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastRequestBody { get; private set; }

        public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content != null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }
            return _responder(request);
        }
    }

    private static GeminiVisionService CreateService(
        FakeHttpMessageHandler handler,
        string apiKey = "TEST_API_KEY",
        string defaultModel = "gemini-2.5-flash")
    {
        var httpClient = new HttpClient(handler);
        var options = Options.Create(new GeminiOptions
        {
            ApiKey = apiKey,
            DefaultModel = defaultModel,
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta/models"
        });
        return new GeminiVisionService(httpClient, options, NullLogger<GeminiVisionService>.Instance);
    }

    [Fact]
    public async Task AnalyzeImageAsync_EmptyImageBytes_ReturnsValidationError()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var service = CreateService(handler);

        var request = new ImageAnalysisRequest
        {
            ImageBytes = Array.Empty<byte>(),
            MimeType = "image/png"
        };

        var result = await service.AnalyzeImageAsync(request);

        Assert.False(result.Success);
        Assert.Contains("празен файл", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task AnalyzeImageAsync_UnsupportedMimeType_ReturnsValidationError()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var service = CreateService(handler);

        var request = new ImageAnalysisRequest
        {
            ImageBytes = new byte[] { 1, 2, 3, 4 },
            MimeType = "application/pdf"
        };

        var result = await service.AnalyzeImageAsync(request);

        Assert.False(result.Success);
        Assert.Contains("Неподдържан формат", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task AnalyzeImageAsync_MissingApiKey_ReturnsConfigurationError()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var service = CreateService(handler, apiKey: "");

        var request = new ImageAnalysisRequest
        {
            ImageBytes = new byte[] { 10, 20, 30 },
            MimeType = "image/png"
        };

        var result = await service.AnalyzeImageAsync(request);

        Assert.False(result.Success);
        Assert.Contains("API ключ", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnalyzeImageAsync_ValidRequest_SendsBase64AndReturnsExtractedDescription()
    {
        var fakeJsonResponse = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "text": "На изображението се вижда синя архитектурна диаграма с три модула."
                  }
                ]
              }
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(fakeJsonResponse, Encoding.UTF8, "application/json")
        });

        var service = CreateService(handler);
        var sampleBytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };

        var request = new ImageAnalysisRequest
        {
            ImageBytes = sampleBytes,
            MimeType = "image/png",
            Prompt = "Опиши схемата.",
            ModelName = "gemini-2.5-flash"
        };

        var result = await service.AnalyzeImageAsync(request);

        Assert.True(result.Success);
        Assert.Equal("На изображението се вижда синя архитектурна диаграма с три модула.", result.Description);
        Assert.Equal("gemini-2.5-flash", result.ModelUsed);
        Assert.Equal("image/png", result.MimeType);
        Assert.Equal(sampleBytes.Length, result.ImageSizeBytes);

        Assert.NotNull(handler.LastRequest);
        Assert.Contains("gemini-2.5-flash:generateContent", handler.LastRequest!.RequestUri!.ToString());
        Assert.NotNull(handler.LastRequestBody);
        Assert.Contains(Convert.ToBase64String(sampleBytes), handler.LastRequestBody);
        Assert.Contains("Опиши схемата.", handler.LastRequestBody);
    }

    [Fact]
    public async Task AnalyzeImageAsync_ApiErrorStatusCode_ReturnsFormattedErrorMessage()
    {
        var errorJson = """
        {
          "error": {
            "code": 400,
            "message": "Invalid argument: image data corrupted."
          }
        }
        """;

        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(errorJson, Encoding.UTF8, "application/json")
        });

        var service = CreateService(handler);
        var request = new ImageAnalysisRequest
        {
            ImageBytes = new byte[] { 1, 2, 3 },
            MimeType = "image/jpeg"
        };

        var result = await service.AnalyzeImageAsync(request);

        Assert.False(result.Success);
        Assert.Contains("400", result.ErrorMessage);
        Assert.Contains("Invalid argument: image data corrupted.", result.ErrorMessage);
    }

    [Fact]
    public async Task VisionController_Analyze_NullFile_ReturnsBadRequest()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var service = CreateService(handler);
        var controller = new VisionController(service, NullLogger<VisionController>.Instance);

        var actionResult = await controller.Analyze(null, "Тест", "gemini-2.5-flash");

        var badRequest = Assert.IsType<BadRequestObjectResult>(actionResult.Result);
        var payload = Assert.IsType<ImageAnalysisResult>(badRequest.Value);
        Assert.False(payload.Success);
    }

    [Fact]
    public async Task VisionController_Analyze_ValidFile_ReturnsOkWithResult()
    {
        var fakeJsonResponse = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  { "text": "Тестово описание от контролера." }
                ]
              }
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(fakeJsonResponse, Encoding.UTF8, "application/json")
        });

        var service = CreateService(handler);
        var controller = new VisionController(service, NullLogger<VisionController>.Instance);

        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        using var stream = new MemoryStream(bytes);
        IFormFile formFile = new FormFile(stream, 0, bytes.Length, "image", "test.png")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png"
        };

        var actionResult = await controller.Analyze(formFile, "Опиши снимката", "gemini-2.5-flash");

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var payload = Assert.IsType<ImageAnalysisResult>(okResult.Value);
        Assert.True(payload.Success);
        Assert.Equal("Тестово описание от контролера.", payload.Description);
    }

    private static HttpResponseMessage OkGemini(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            System.Text.Json.JsonSerializer.Serialize(new
            {
                candidates = new[] { new { content = new { parts = new[] { new { text } } } } }
            }),
            Encoding.UTF8, "application/json")
    };

    [Fact]
    public async Task Task1_AnalyzeImageAsync_WithGenerationConfig_SendsJsonMimeTypeAndParsesObjects()
    {
        var modelJson = """[{"name":"Кръг","category":"фигура","count":1,"color":"червен","location":"вляво","confidence":0.97},{"name":"Квадрат","category":"фигура","count":1,"color":"син","location":"център","confidence":0.95}]""";
        var handler = new FakeHttpMessageHandler(_ => OkGemini(modelJson));
        var service = CreateService(handler);

        var result = await service.AnalyzeImageAsync(
            new ImageAnalysisRequest { ImageBytes = new byte[] { 1, 2, 3 }, MimeType = "image/png" },
            GenerationConfig.ForObjectDetection());

        Assert.True(result.Success);
        Assert.Contains("\"generationConfig\"", handler.LastRequestBody);
        Assert.Contains("\"responseMimeType\":\"application/json\"", handler.LastRequestBody);
        Assert.Contains("\"responseSchema\"", handler.LastRequestBody);
        Assert.NotNull(result.DetectedObjects);
        Assert.Equal(2, result.DetectedObjects!.Count);
        Assert.Equal("Кръг", result.DetectedObjects[0].Name);
        Assert.Equal(0.95, result.DetectedObjects[1].Confidence, 2);
    }

    [Fact]
    public async Task Task1_AnalyzeImageAsync_WithoutGenerationConfig_DoesNotSendIt()
    {
        var handler = new FakeHttpMessageHandler(_ => OkGemini("Обикновено описание."));
        var service = CreateService(handler);

        var result = await service.AnalyzeImageAsync(
            new ImageAnalysisRequest { ImageBytes = new byte[] { 1, 2, 3 }, MimeType = "image/png" });

        Assert.True(result.Success);
        Assert.DoesNotContain("responseMimeType", handler.LastRequestBody);
        Assert.Null(result.DetectedObjects);
    }

    [Fact]
    public async Task Task1_AnalyzeImageAsync_InvalidJsonFromModel_ReturnsError()
    {
        var handler = new FakeHttpMessageHandler(_ => OkGemini("това не е JSON"));
        var service = CreateService(handler);

        var result = await service.AnalyzeImageAsync(
            new ImageAnalysisRequest { ImageBytes = new byte[] { 1 }, MimeType = "image/png" },
            GenerationConfig.ForObjectDetection());

        Assert.False(result.Success);
        Assert.Contains("JSON", result.ErrorMessage);
    }
}
