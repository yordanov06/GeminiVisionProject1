using GeminiVisionApp.Models;
using GeminiVisionApp.Services;
using Microsoft.AspNetCore.Mvc;

namespace GeminiVisionApp.Controllers;

[ApiController]
[Route("api/[controller]")]
public class VisionController : ControllerBase
{
    private const string DefaultDescribePrompt =
        "Опиши подробно какво се вижда на това изображение на български език. Посочи основните обекти, цветове, текст и контекст.";

    private const string DefaultDetectPrompt =
        "Разпознай всички обекти на изображението. За всеки обект върни име (на български), категория, брой, основен цвят, местоположение в кадъра и увереност от 0 до 1.";

    private const string DefaultComparePrompt =
        "Разчети целия ръкописен текст или таблица от изображението. Ако е таблица, представи я като Markdown таблица. Отбележи думите или клетките, в които не си сигурен.";

    private const string DefaultTwoImagesPrompt =
        "Сравни двете изображения. Изброй в отделни списъци: 1) приликите и 2) разликите между тях (обекти, цветове, позиции, текст).";

    private readonly IGeminiVisionService _visionService;
    private readonly ILogger<VisionController> _logger;

    public VisionController(IGeminiVisionService visionService, ILogger<VisionController> logger)
    {
        _visionService = visionService ?? throw new ArgumentNullException(nameof(visionService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [HttpPost("analyze")]
    public async Task<ActionResult<ImageAnalysisResult>> Analyze(
        [FromForm] IFormFile? image,
        [FromForm] string? prompt,
        [FromForm] string? model,
        [FromForm] bool jsonOutput = false,
        CancellationToken cancellationToken = default)
    {
        if (image == null || image.Length == 0)
        {
            return BadRequest(new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Моля, изберете и качете валидно изображение."
            });
        }

        var request = await BuildRequestAsync(image, prompt, model,
            jsonOutput ? DefaultDetectPrompt : DefaultDescribePrompt, cancellationToken);

        var generationConfig = jsonOutput ? GenerationConfig.ForObjectDetection() : null;

        _logger.LogInformation("Анализиране на изображение '{FileName}' ({Size} байта) с модел {Model}, JSON: {Json}",
            request.FileName, request.ImageBytes.Length, request.ModelName, jsonOutput);

        var result = await _visionService.AnalyzeImageAsync(request, generationConfig, cancellationToken);
        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }

    [HttpPost("objects")]
    public async Task<ActionResult<List<DetectedObject>>> DetectObjects(
        [FromForm] IFormFile? image,
        [FromForm] string? prompt,
        [FromForm] string? model,
        CancellationToken cancellationToken = default)
    {
        if (image == null || image.Length == 0)
        {
            return BadRequest(new { errorMessage = "Моля, изберете и качете валидно изображение." });
        }

        var request = await BuildRequestAsync(image, prompt, model, DefaultDetectPrompt, cancellationToken);
        var result = await _visionService.AnalyzeImageAsync(request, GenerationConfig.ForObjectDetection(), cancellationToken);

        if (!result.Success)
        {
            return BadRequest(new { errorMessage = result.ErrorMessage });
        }

        return Ok(result.DetectedObjects ?? new List<DetectedObject>());
    }

    [HttpPost("compare-models")]
    public async Task<ActionResult<ModelComparisonResult>> CompareModels(
        [FromForm] IFormFile? image,
        [FromForm] string? prompt,
        [FromForm] List<string>? models,
        CancellationToken cancellationToken = default)
    {
        if (image == null || image.Length == 0)
        {
            return BadRequest(new { errorMessage = "Моля, изберете и качете валидно изображение." });
        }

        var request = await BuildRequestAsync(image, prompt, null, DefaultComparePrompt, cancellationToken);

        _logger.LogInformation("Сравнение на модели {Models} за '{FileName}'",
            models == null ? "(по подразбиране)" : string.Join(", ", models), request.FileName);

        var comparison = await _visionService.CompareModelsAsync(request, models, cancellationToken);
        return Ok(comparison);
    }

    [HttpPost("compare-images")]
    public async Task<ActionResult<ImageAnalysisResult>> CompareImages(
        [FromForm] IFormFile? image1,
        [FromForm] IFormFile? image2,
        [FromForm] string? prompt,
        [FromForm] string? model,
        CancellationToken cancellationToken = default)
    {
        if (image1 == null || image1.Length == 0 || image2 == null || image2.Length == 0)
        {
            return BadRequest(new ImageAnalysisResult
            {
                Success = false,
                ErrorMessage = "Моля, качете и двете изображения."
            });
        }

        var request = await BuildRequestAsync(image1, prompt, model, DefaultTwoImagesPrompt, cancellationToken);
        request.AdditionalImages.Add(new ImageInput
        {
            ImageBytes = await ReadAllBytesAsync(image2, cancellationToken),
            MimeType = string.IsNullOrWhiteSpace(image2.ContentType) ? "image/png" : image2.ContentType,
            FileName = image2.FileName
        });

        _logger.LogInformation("Сравнение на изображения '{File1}' и '{File2}' с модел {Model}",
            image1.FileName, image2.FileName, request.ModelName);

        var result = await _visionService.AnalyzeImageAsync(request, null, cancellationToken);
        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }

    [HttpGet("health")]
    public IActionResult Health()
    {
        return Ok(new
        {
            Status = "Healthy",
            Service = "Gemini Multimodal Vision API",
            Timestamp = DateTime.UtcNow
        });
    }

    private static async Task<ImageAnalysisRequest> BuildRequestAsync(
        IFormFile image,
        string? prompt,
        string? model,
        string defaultPrompt,
        CancellationToken cancellationToken)
    {
        return new ImageAnalysisRequest
        {
            ImageBytes = await ReadAllBytesAsync(image, cancellationToken),
            MimeType = string.IsNullOrWhiteSpace(image.ContentType) ? "image/png" : image.ContentType,
            FileName = image.FileName,
            Prompt = string.IsNullOrWhiteSpace(prompt) ? defaultPrompt : prompt,
            ModelName = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash" : model
        };
    }

    private static async Task<byte[]> ReadAllBytesAsync(IFormFile file, CancellationToken cancellationToken)
    {
        using var memoryStream = new MemoryStream();
        await file.CopyToAsync(memoryStream, cancellationToken);
        return memoryStream.ToArray();
    }
}
