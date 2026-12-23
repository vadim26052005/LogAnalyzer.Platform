using System.Text.Json.Nodes;
using LogAnalyzer.Platform.Models;
using LogAnalyzer.Platform.Services;
using Microsoft.AspNetCore.Mvc;

namespace LogAnalyzer.Platform.Controllers;

/// <summary>
/// Веб-платформа: объединяет LogAnalyzer API и API одногруппника.
/// </summary>
[ApiController]
[Route("api/platform")]
[Produces("application/json")]
public class PlatformController : ControllerBase
{
    private readonly IntegrationService _integration;
    private readonly IHttpClientFactory _factory;

    public PlatformController(IntegrationService integration, IHttpClientFactory factory)
    {
        _integration = integration;
        _factory = factory;
    }

    /// <summary>Проверить доступность сервисов, входящих в платформу.</summary>
    /// <response code="200">Состояние LogAnalyzer API и API одногруппника.</response>
    [HttpGet("status")]
    [ProducesResponseType(typeof(List<ServiceStatus>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken ct)
        => Ok(await _integration.GetStatusAsync(ct));

    /// <summary>
    /// Запустить сценарий интеграции: загрузка архива в LogAnalyzer API → получение событий →
    /// отчёт → расчёт критичности на платформе → передача результата в API одногруппника.
    /// </summary>
    /// <remarks>
    /// Пример запроса:
    ///
    ///     POST /api/platform/analyze
    ///     {
    ///        "fileName": "platform_test.zip",
    ///        "lgpFiles": ["20261202120000.lgp"],
    ///        "dictionaryFile": "1Cv8.lgf",
    ///        "format": "csv",
    ///        "notifyPartner": true
    ///     }
    ///
    /// </remarks>
    /// <response code="200">Сценарий выполнен полностью или частично (см. поля success и partial).</response>
    /// <response code="400">Не заполнено имя архива.</response>
    /// <response code="422">LogAnalyzer API отклонил входные данные.</response>
    /// <response code="503">LogAnalyzer API недоступен.</response>
    [HttpPost("analyze")]
    [ProducesResponseType(typeof(AnalyzeResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(AnalyzeResult), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(AnalyzeResult), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Analyze([FromBody] AnalyzeRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.FileName))
            return BadRequest(new ErrorResponse { Error = "Укажите имя архива (fileName)." });

        var result = await _integration.RunAsync(request, ct);
        if (result.Success) return Ok(result);

        var first = result.Steps.FirstOrDefault(s => s.Status == "error");
        return first?.HttpStatus is 400 or 422
            ? UnprocessableEntity(result)
            : StatusCode(StatusCodes.Status503ServiceUnavailable, result);
    }

    /// <summary>Получить события из LogAnalyzer API (прокси с фильтрацией).</summary>
    /// <param name="level">Уровень: E, W, I, N.</param>
    /// <param name="search">Поиск по имени события или метаданным.</param>
    /// <response code="200">Шаг с ответом LogAnalyzer API.</response>
    /// <response code="503">LogAnalyzer API недоступен.</response>
    [HttpGet("events")]
    [ProducesResponseType(typeof(StepResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(StepResult), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Events([FromQuery] string? level, [FromQuery] string? search, CancellationToken ct)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(level)) query.Add("level=" + Uri.EscapeDataString(level));
        if (!string.IsNullOrWhiteSpace(search)) query.Add("search=" + Uri.EscapeDataString(search));
        var path = "/api/v1/events" + (query.Count > 0 ? "?" + string.Join("&", query) : "");

        var r = await ApiCaller.SendAsync(_factory.CreateClient(IntegrationService.LogAnalyzerClient),
            _integration.LogAnalyzerOptions, "Получение событий", HttpMethod.Get, path, null, ct);
        r.Step.Step = 1;
        return r.Ok ? Ok(r.Step) : StatusCode(r.Step.HttpStatus is >= 400 and < 500 ? r.Step.HttpStatus.Value : 503, r.Step);
    }

    /// <summary>Скачать файл отчёта из LogAnalyzer API через платформу.</summary>
    /// <param name="id">GUID отчёта.</param>
    /// <param name="format">json, csv или html.</param>
    /// <response code="200">Файл отчёта.</response>
    /// <response code="404">Отчёт не найден.</response>
    /// <response code="503">LogAnalyzer API недоступен.</response>
    [HttpGet("reports/{id:guid}/file")]
    [Produces("application/json", "text/csv", "text/html")]
    public async Task<IActionResult> ReportFile(Guid id, [FromQuery] string format = "csv", CancellationToken ct = default)
    {
        var client = _factory.CreateClient(IntegrationService.LogAnalyzerClient);
        try
        {
            using var resp = await client.GetAsync($"/api/v1/reports/{id}/file?format={Uri.EscapeDataString(format)}", ct);
            if (!resp.IsSuccessStatusCode)
                return StatusCode((int)resp.StatusCode, new ErrorResponse { Error = $"LogAnalyzer API вернул {(int)resp.StatusCode}" });
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            var type = resp.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            return File(bytes, type, $"report-{id}.{format}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return StatusCode(503, new ErrorResponse { Error = "LogAnalyzer API недоступен: " + ex.Message });
        }
    }

    /// <summary>Отправить произвольные данные в API одногруппника (ручная проверка интеграции).</summary>
    /// <response code="200">Шаг с ответом API одногруппника.</response>
    /// <response code="503">API одногруппника не настроен или недоступен.</response>
    [HttpPost("partner/send")]
    [ProducesResponseType(typeof(StepResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(StepResult), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> PartnerSend([FromBody] JsonObject body, CancellationToken ct)
    {
        var o = _integration.PartnerOptions;
        var r = await ApiCaller.SendAsync(_factory.CreateClient(IntegrationService.PartnerClient), o,
            "Передача в API одногруппника", HttpMethod.Post, o.NotifyPath, body, ct);
        r.Step.Step = 1;
        return r.Ok ? Ok(r.Step) : StatusCode(r.Step.HttpStatus is >= 400 and < 500 ? r.Step.HttpStatus.Value : 503, r.Step);
    }

    /// <summary>Настройки платформы, которые нужны интерфейсу (адреса сервисов).</summary>
    [HttpGet("config")]
    public IActionResult Config() => Ok(new
    {
        logAnalyzer = new { _integration.LogAnalyzerOptions.Name, _integration.LogAnalyzerOptions.BaseUrl },
        partner = new
        {
            _integration.PartnerOptions.Name,
            _integration.PartnerOptions.BaseUrl,
            _integration.PartnerOptions.NotifyPath,
            Configured = _integration.PartnerOptions.IsConfigured
        }
    });
}
