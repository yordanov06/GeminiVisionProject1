using GeminiVisionApp.Models;

namespace GeminiVisionApp.Services;

public interface IGeminiVisionService
{
    Task<ImageAnalysisResult> AnalyzeImageAsync(
        ImageAnalysisRequest request,
        GenerationConfig? generationConfig = null,
        CancellationToken cancellationToken = default);
}
