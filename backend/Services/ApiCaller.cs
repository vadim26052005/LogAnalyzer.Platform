using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogAnalyzer.Platform.Models;

namespace LogAnalyzer.Platform.Services;

/// <summary>Настройки внешнего сервиса (appsettings.json → Services:*).</summary>
public class ServiceOptions
{
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string HealthPath { get; set; } = "/";
    public string NotifyPath { get; set; } = "/";
    public int TimeoutSeconds { get; set; } = 15;

    public bool IsConfigured => Uri.TryCreate(BaseUrl, UriKind.Absolute, out _);
}

/// <summary>
/// Выполняет HTTP-запрос к внешнему API и превращает результат в шаг сценария:
/// замеряет время, разбирает JSON и переводит сетевые ошибки в понятные сообщения.
/// </summary>
public static class ApiCaller
{
    public record CallResult(StepResult Step, JsonNode? Json, bool Ok);

    public static async Task<CallResult> SendAsync(
        HttpClient client, ServiceOptions options, string stepName,
        HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        var step = new StepResult
        {
            Name = stepName,
            Service = options.Name,
            Method = method.Method,
            Url = options.IsConfigured ? new Uri(new Uri(options.BaseUrl), path).ToString() : path,
            Request = body?.DeepClone()
        };

        if (!options.IsConfigured)
        {
            step.Status = "skipped";
            step.Message = $"Адрес сервиса «{options.Name}» не задан в настройках платформы.";
            return new CallResult(step, null, false);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body != null)
                request.Content = JsonContent.Create(body);

            using var response = await client.SendAsync(request, ct);
            step.HttpStatus = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync(ct);
            var json = TryParse(text);
            step.Response = json ?? (string.IsNullOrWhiteSpace(text) ? null : JsonValue.Create(Truncate(text)));

            if (response.IsSuccessStatusCode)
            {
                step.Status = "ok";
                return new CallResult(step, json, true);
            }

            step.Status = "error";
            var apiError = json?["error"]?.ToString() ?? json?["title"]?.ToString();
            step.Message = $"{options.Name} вернул {(int)response.StatusCode} {response.ReasonPhrase}" +
                           (apiError != null ? $": {apiError}" : "");
            return new CallResult(step, json, false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            step.Status = "error";
            step.Message = $"{options.Name} не ответил за {options.TimeoutSeconds} с (таймаут).";
            return new CallResult(step, null, false);
        }
        catch (HttpRequestException ex)
        {
            step.Status = "error";
            step.Message = $"{options.Name} недоступен: {ex.Message}";
            return new CallResult(step, null, false);
        }
        finally
        {
            step.DurationMs = sw.ElapsedMilliseconds;
        }
    }

    private static JsonNode? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    private static string Truncate(string s) => s.Length <= 2000 ? s : s[..2000] + "…";
}
