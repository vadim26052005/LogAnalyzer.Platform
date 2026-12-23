using System.Text.Json.Nodes;

namespace LogAnalyzer.Platform.Models;

/// <summary>Запрос на запуск сценария интеграции.</summary>
public class AnalyzeRequest
{
    /// <summary>Имя архива журнала регистрации.</summary>
    /// <example>platform_test.zip</example>
    public string FileName { get; set; } = "";
    /// <summary>Файлы журнала .lgp.</summary>
    public List<string> LgpFiles { get; set; } = new();
    /// <summary>Файл словаря .lgf.</summary>
    /// <example>1Cv8.lgf</example>
    public string DictionaryFile { get; set; } = "";
    /// <summary>Формат отчёта: json, csv или html.</summary>
    /// <example>csv</example>
    public string Format { get; set; } = "csv";
    /// <summary>Передавать ли результат анализа в API одногруппника.</summary>
    public bool NotifyPartner { get; set; } = true;
}

/// <summary>Один шаг сценария: обращение к одному из сервисов.</summary>
public class StepResult
{
    public int Step { get; set; }
    /// <summary>Название шага.</summary>
    public string Name { get; set; } = "";
    /// <summary>Какой сервис вызывался: LogAnalyzer API, API одногруппника или сама платформа.</summary>
    public string Service { get; set; } = "";
    public string Method { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>ok, error, skipped.</summary>
    public string Status { get; set; } = "ok";
    public int? HttpStatus { get; set; }
    public long DurationMs { get; set; }
    public JsonNode? Request { get; set; }
    public JsonNode? Response { get; set; }
    /// <summary>Пояснение для пользователя (особенно при ошибке).</summary>
    public string? Message { get; set; }
}

/// <summary>Итог работы бизнес-логики интеграции.</summary>
public class IntegrationSummary
{
    public Guid? ArchiveId { get; set; }
    public Guid? ReportId { get; set; }
    public int EventsCount { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public int UnprocessedCount { get; set; }
    /// <summary>Доля ошибок среди событий, %.</summary>
    public double ErrorRate { get; set; }
    /// <summary>Уровень критичности: OK, WARNING, HIGH, CRITICAL.</summary>
    public string Severity { get; set; } = "OK";
    /// <summary>Рекомендация, сформированная платформой.</summary>
    public string Recommendation { get; set; } = "";
    /// <summary>Ошибки (уровень E), полученные из LogAnalyzer API.</summary>
    public List<JsonNode?> TopErrors { get; set; } = new();
    /// <summary>Данные были приняты API одногруппника.</summary>
    public bool PartnerDelivered { get; set; }
    /// <summary>Ответ API одногруппника.</summary>
    public JsonNode? PartnerResponse { get; set; }
}

/// <summary>Результат сценария интеграции.</summary>
public class AnalyzeResult
{
    /// <summary>Все обязательные шаги выполнены.</summary>
    public bool Success { get; set; }
    /// <summary>Основная часть выполнена, но API одногруппника недоступен или отклонил данные.</summary>
    public bool Partial { get; set; }
    public string Message { get; set; } = "";
    public List<StepResult> Steps { get; set; } = new();
    public IntegrationSummary Summary { get; set; } = new();
}

/// <summary>Состояние одного сервиса.</summary>
public class ServiceStatus
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public bool Configured { get; set; }
    public bool Available { get; set; }
    public int? HttpStatus { get; set; }
    public long DurationMs { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>Ответ с ошибкой.</summary>
public class ErrorResponse
{
    public string Error { get; set; } = "";
}
