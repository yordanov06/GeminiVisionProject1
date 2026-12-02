using GeminiVisionApp.Models;

namespace GeminiVisionApp.Services;

public interface IGeminiVisionService
{
    Task<ImageAnalysisResult> AnalyzeImageAsync(
        ImageAnalysisRequest request,
        GenerationConfig? generationConfig = null,
        CancellationToken cancellationToken = default);

    Task<ModelComparisonResult> CompareModelsAsync(
        ImageAnalysisRequest request,
        IEnumerable<string>? models = null,
        CancellationToken cancellationToken = default);
}
