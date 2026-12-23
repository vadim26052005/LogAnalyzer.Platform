using System.Diagnostics;
using System.Text.Json.Nodes;
using LogAnalyzer.Platform.Models;
using Microsoft.Extensions.Options;

namespace LogAnalyzer.Platform.Services;

/// <summary>
/// Бизнес-логика платформы: последовательно вызывает LogAnalyzer API,
/// обрабатывает полученные данные и передаёт итог в API одногруппника.
/// </summary>
public class IntegrationService
{
    public const string LogAnalyzerClient = "logAnalyzer";
    public const string PartnerClient = "partner";

    private readonly IHttpClientFactory _factory;
    private readonly ServiceOptions _api;
    private readonly ServiceOptions _partner;

    public IntegrationService(IHttpClientFactory factory, IOptionsSnapshot<ServiceOptions> options)
    {
        _factory = factory;
        _api = options.Get(LogAnalyzerClient);
        _partner = options.Get(PartnerClient);
    }

    public ServiceOptions LogAnalyzerOptions => _api;
    public ServiceOptions PartnerOptions => _partner;

    /// <summary>Полный сценарий: загрузка → события → отчёт → анализ → передача партнёру.</summary>
    public async Task<AnalyzeResult> RunAsync(AnalyzeRequest req, CancellationToken ct)
    {
        var result = new AnalyzeResult();
        var api = _factory.CreateClient(LogAnalyzerClient);

        // Шаг 1. Загрузка архива в LogAnalyzer API
        var uploadBody = new JsonObject
        {
            ["fileName"] = req.FileName,
            ["lgpFiles"] = new JsonArray(req.LgpFiles.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
            ["dictionaryFile"] = req.DictionaryFile,
            ["format"] = req.Format
        };
        var upload = await Add(result, ApiCaller.SendAsync(api, _api, "Загрузка и парсинг архива",
            HttpMethod.Post, "/api/v1/logs", uploadBody, ct));
        if (!upload.Ok)
            return Fail(result, upload.Step.HttpStatus is 400 or 422
                ? "LogAnalyzer API отклонил входные данные. Исправьте параметры и повторите."
                : "LogAnalyzer API недоступен, сценарий остановлен. " + upload.Step.Message);

        var archiveId = Guid.TryParse(upload.Json?["archiveId"]?.ToString(), out var aId) ? aId : (Guid?)null;
        var s = result.Summary;
        s.ArchiveId = archiveId;
        s.EventsCount = upload.Json?["eventsCount"]?.GetValue<int>() ?? 0;
        s.UnprocessedCount = upload.Json?["unprocessedCount"]?.GetValue<int>() ?? 0;

        // Шаг 2. Получение событий архива
        var events = await Add(result, ApiCaller.SendAsync(api, _api, "Получение событий",
            HttpMethod.Get, "/api/v1/events", null, ct));
        if (!events.Ok)
            return Fail(result, "Не удалось получить события из LogAnalyzer API.");
        ShrinkResponse(events.Step, 3);

        // Шаг 3. Формирование отчёта
        var reportBody = new JsonObject { ["archiveId"] = archiveId?.ToString(), ["format"] = req.Format };
        var report = await Add(result, ApiCaller.SendAsync(api, _api, "Формирование отчёта",
            HttpMethod.Post, "/api/v1/reports", reportBody, ct));
        if (!report.Ok)
            return Fail(result, "LogAnalyzer API не смог сформировать отчёт.");
        s.ReportId = Guid.TryParse(report.Json?["reportId"]?.ToString(), out var rId) ? rId : null;

        // Шаг 4. Обработка данных на платформе (бизнес-логика)
        var sw = Stopwatch.StartNew();
        var files = new HashSet<string>(req.LgpFiles, StringComparer.OrdinalIgnoreCase);
        var own = (events.Json as JsonArray ?? new JsonArray())
            .Where(e => files.Contains(e?["sourceFile"]?.ToString() ?? ""))
            .ToList();
        var errors = own.Where(e => e?["level"]?.ToString() == "E").ToList();
        s.ErrorCount = errors.Count;
        s.WarningCount = own.Count(e => e?["level"]?.ToString() == "W");
        s.ErrorRate = s.EventsCount == 0 ? 0 : Math.Round(100.0 * s.ErrorCount / s.EventsCount, 1);
        (s.Severity, s.Recommendation) = Classify(s);
        s.TopErrors = errors.Take(5).Select(e => (JsonNode?)new JsonObject
        {
            ["date"] = e?["date"]?.DeepClone(),
            ["eventName"] = e?["eventName"]?.DeepClone(),
            ["computer"] = e?["computer"]?.DeepClone(),
            ["metadata"] = e?["metadata"]?.DeepClone(),
            ["location"] = e?["location"]?.DeepClone()
        }).ToList();

        result.Steps.Add(new StepResult
        {
            Step = result.Steps.Count + 1,
            Name = "Анализ и расчёт критичности",
            Service = "Платформа",
            Method = "—",
            Url = "IntegrationService.Classify",
            Status = "ok",
            DurationMs = sw.ElapsedMilliseconds,
            Response = new JsonObject
            {
                ["eventsCount"] = s.EventsCount,
                ["errorCount"] = s.ErrorCount,
                ["warningCount"] = s.WarningCount,
                ["unprocessedCount"] = s.UnprocessedCount,
                ["errorRate"] = s.ErrorRate,
                ["severity"] = s.Severity
            },
            Message = s.Recommendation
        });

        // Шаг 5. Передача результата в API одногруппника
        if (!req.NotifyPartner)
        {
            result.Steps.Add(new StepResult
            {
                Step = result.Steps.Count + 1, Name = "Передача в API одногруппника", Service = _partner.Name,
                Method = "POST", Url = _partner.NotifyPath, Status = "skipped",
                Message = "Передача отключена пользователем."
            });
        }
        else
        {
            var payload = BuildPartnerPayload(req, s);
            var partner = _factory.CreateClient(PartnerClient);
            var sent = await Add(result, ApiCaller.SendAsync(partner, _partner, "Передача в API одногруппника",
                HttpMethod.Post, _partner.NotifyPath, payload, ct));
            s.PartnerDelivered = sent.Ok;
            s.PartnerResponse = sent.Json?.DeepClone();
            if (!sent.Ok)
            {
                result.Success = true;
                result.Partial = true;
                result.Message = "Анализ выполнен, но API одногруппника не принял данные: " + sent.Step.Message;
                return result;
            }
        }

        result.Success = true;
        result.Message = req.NotifyPartner
            ? "Сценарий выполнен полностью: данные обработаны и переданы в API одногруппника."
            : "Анализ выполнен (без передачи в API одногруппника).";
        return result;
    }

    /// <summary>Правила расчёта критичности по результатам анализа журнала.</summary>
    public static (string Severity, string Recommendation) Classify(IntegrationSummary s)
    {
        if (s.ErrorCount == 0 && s.UnprocessedCount == 0)
            return ("OK", "Ошибок не обнаружено, действия не требуются.");
        if (s.ErrorCount == 0)
            return ("WARNING", $"Ошибок нет, но {s.UnprocessedCount} строк(и) не разобраны — проверьте словарь .lgf.");
        if (s.ErrorRate >= 30 || s.ErrorCount >= 5)
            return ("CRITICAL", $"Критично: {s.ErrorCount} ошибок ({s.ErrorRate}% событий). Требуется срочный разбор.");
        return ("HIGH", $"Найдено ошибок: {s.ErrorCount} ({s.ErrorRate}% событий). Нужен разбор администратором.");
    }

    /// <summary>Данные, которые платформа отправляет в API одногруппника.</summary>
    public JsonObject BuildPartnerPayload(AnalyzeRequest req, IntegrationSummary s) => new()
    {
        ["source"] = "LogAnalyzer Platform",
        ["title"] = $"[{s.Severity}] Журнал 1С «{req.FileName}»: ошибок {s.ErrorCount}",
        ["message"] = s.Recommendation,
        ["severity"] = s.Severity,
        ["archiveId"] = s.ArchiveId?.ToString(),
        ["reportId"] = s.ReportId?.ToString(),
        ["fileName"] = req.FileName,
        ["eventsCount"] = s.EventsCount,
        ["errorCount"] = s.ErrorCount,
        ["warningCount"] = s.WarningCount,
        ["unprocessedCount"] = s.UnprocessedCount,
        ["errorRate"] = s.ErrorRate,
        ["reportUrl"] = s.ReportId == null || !_api.IsConfigured
            ? null
            : new Uri(new Uri(_api.BaseUrl), $"/api/v1/reports/{s.ReportId}/file?format={req.Format}").ToString(),
        ["errors"] = new JsonArray(s.TopErrors.Select(e => e?.DeepClone()).ToArray())
    };

    /// <summary>Проверка доступности обоих сервисов.</summary>
    public async Task<List<ServiceStatus>> GetStatusAsync(CancellationToken ct)
    {
        var tasks = new[]
        {
            Check("logAnalyzer", _api, _factory.CreateClient(LogAnalyzerClient), "/api/v1/events", ct),
            Check("partner", _partner, _factory.CreateClient(PartnerClient), _partner.HealthPath, ct)
        };
        return (await Task.WhenAll(tasks)).ToList();
    }

    private static async Task<ServiceStatus> Check(string key, ServiceOptions o, HttpClient c, string path, CancellationToken ct)
    {
        var r = await ApiCaller.SendAsync(c, o, "health", HttpMethod.Get, path, null, ct);
        return new ServiceStatus
        {
            Key = key,
            Name = o.Name,
            BaseUrl = o.BaseUrl,
            Configured = o.IsConfigured,
            // сервис считаем доступным, если он ответил (даже кодом 4xx — значит, он работает)
            Available = r.Step.HttpStatus is > 0 and < 500,
            HttpStatus = r.Step.HttpStatus,
            DurationMs = r.Step.DurationMs,
            Message = r.Step.HttpStatus is > 0 and < 500 ? "Сервис отвечает" : r.Step.Message ?? ""
        };
    }

    private static async Task<ApiCaller.CallResult> Add(AnalyzeResult result, Task<ApiCaller.CallResult> call)
    {
        var r = await call;
        r.Step.Step = result.Steps.Count + 1;
        result.Steps.Add(r.Step);
        return r;
    }

    private static AnalyzeResult Fail(AnalyzeResult result, string message)
    {
        result.Success = false;
        result.Message = message;
        return result;
    }

    /// <summary>Чтобы не раздувать ответ, в шаге оставляем только первые элементы массива.</summary>
    private static void ShrinkResponse(StepResult step, int keep)
    {
        if (step.Response is JsonArray arr && arr.Count > keep)
        {
            var total = arr.Count;
            step.Response = new JsonObject
            {
                ["total"] = total,
                ["first"] = new JsonArray(arr.Take(keep).Select(x => x?.DeepClone()).ToArray())
            };
        }
    }
}
