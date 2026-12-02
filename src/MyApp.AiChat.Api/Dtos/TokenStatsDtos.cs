namespace MyApp.AiChatApi.Dtos;

/// <summary>Расход токенов за один день (по местному времени клиента) на одной модели.</summary>
public record TokenStatRow(
    string Date,
    Guid ModelId,
    string ModelName,
    long InputTokens,
    long OutputTokens,
    int Requests);

/// <param name="From">Первый день периода, YYYY-MM-DD (местное время клиента).</param>
/// <param name="To">Последний день периода (сегодня у клиента).</param>
/// <param name="Rows">Только дни и модели, на которые были запросы.</param>
public record TokenStatsResponse(int Days, string From, string To, IReadOnlyList<TokenStatRow> Rows);
