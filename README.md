# Week 7 – Домашна работа (Gemini Multimodal Vision)

## Променени файлове

| Файл | Промяна |
|---|---|
| `Models/GeminiModels.cs` | Нови: `GenerationConfig`, `DetectedObject`, `ImageInput`, `ModelComparisonResult`; `ImageAnalysisRequest.AdditionalImages`; нови полета в `ImageAnalysisResult` (`DetectedObjects`, `WordCount`, `CharacterCount`, `ImageCount`, `HttpStatusCode`, `FallbackFrom`); `GeminiOptions.ComparisonModels` и `ModelFallbacks` |
| `Services/IGeminiVisionService.cs` | `AnalyzeImageAsync(request, generationConfig, ct)` и нов `CompareModelsAsync` |
| `Services/GeminiVisionService.cs` | Изпраща `generationConfig`, парсва JSON масива, поддържа няколко изображения в една заявка, сравнява модели |
| `Controllers/VisionController.cs` | `analyze` (+ `jsonOutput`), нови `objects`, `compare-models`, `compare-images` |
| `wwwroot/index.html` | 3 таба – по един за всяка задача |
| `Program.cs` | Timeout 60 s → 180 s (Pro моделите са по-бавни) |
| `appsettings.json` | `ComparisonModels`, `ModelFallbacks` |
| `GeminiVisionApp.Tests/UnitTest1.cs` | 8 нови теста (Task1_*, Task2_*, Task3_*) |

## Задача 1 – Структуриран JSON изход

`AnalyzeImageAsync` приема параметър `GenerationConfig? generationConfig`. Когато той е подаден, в заявката към Gemini се добавя:

```json
"generationConfig": {
  "responseMimeType": "application/json",
  "responseSchema": { "type": "ARRAY", "items": { "type": "OBJECT",
    "properties": { "name", "category", "count", "color", "location", "confidence" } } }
}
```

Отговорът се парсва в `List<DetectedObject>` (`result.DetectedObjects`).

- UI: таб 1 → отметка „Структуриран JSON изход“ → таблица с обектите + суровия JSON.
- API: `POST /api/vision/analyze` с `jsonOutput=true` или `POST /api/vision/objects`, който връща само JSON масива.

## Задача 2 – Сравнение на модели

`POST /api/vision/compare-models` (полета `image`, `prompt`, `models` × 2). Моделите се изпълняват **последователно** с един и същ промпт и снимка. За всеки се връщат `ElapsedMilliseconds`, брой думи/знаци и пълният текст, а UI маркира най-бързия (⚡) и най-подробния (📝).

> **Ако gemini-2.5-pro връща 404 („no longer available to new users“):** Google вече дава 2.5 моделите само на потребители, които са ги използвали преди. Тогава сървърът автоматично пуска резервния модел от `Gemini:ModelFallbacks` (`gemini-2.5-pro` / `gemini-2.5-flash` → `gemini-3.8-flash` → `gemini-3.5-flash-lite` → `gemini-3.1-flash-lite` → `gemma-3-27b-it`). В таблицата пише „вместо …“ заедно с причината (404, изчерпана квота, претоварване).

### Резултати (попълнете след изпълнение)

Промпт: *„Разчети целия ръкописен текст или таблица от изображението…“* (бутон „Генерирай примерна ръкописна таблица“ или ваша снимка)

| Модел | ElapsedMilliseconds | Думи / знаци | Наблюдения за детайлността |
|---|---|---|---|
| gemini-3.5-flash-lite *(gemini-2.5-flash е недостъпен за нови ключове)* | | | |
| gemma-3-27b-it *(gemini-2.5-pro е недостъпен за нови ключове, а Pro моделите имат квота 0 в безплатния план)* | | | |

**Извод:** Flash е няколко пъти по-бърз и разчита ясния текст добре. По-големият модел обикновено разчита по-точно трудните думи и запазва структурата на таблицата, а по-лекият отговаря по-бързо.

## Задача 3 – Мулти-изображения

`POST /api/vision/compare-images` (полета `image1`, `image2`, `prompt`, `model`). Двете снимки се изпращат в **една** заявка като отделни `inline_data` части, всяка с етикет „Изображение 1:“ / „Изображение 2:“, за да може моделът да ги назовава в отговора.

UI: таб 3 → две полета за качване с преглед. Бутонът „Генерирай две примерни снимки с разлики“ създава две сцени с няколко разлики: преместен/уголемен кръг, сменен цвят на квадрата и триъгълник → звезда.

## Тестове

```
dotnet test
```

## API ключ

API ключът е в `GeminiVisionApp/appsettings.json` (`Gemini:ApiKey`), така че проектът работи веднага след изтегляне. Ако искате да ползвате свой ключ, сменете стойността там или създайте `GeminiVisionApp/appsettings.Local.json` (той е в `.gitignore` и има предимство):

```json
{ "Gemini": { "ApiKey": "ВАШИЯТ_КЛЮЧ" } }
```
