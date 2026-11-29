using System.ComponentModel.DataAnnotations;

namespace MyApp.Web.Models;

public record LoginRequest
{
    [Required, StringLength(256, MinimumLength = 3)]
    public string Email { get; init; } = "";

    [Required, StringLength(256, MinimumLength = 1)]
    public string Password { get; init; } = "";

    /// <summary>
    /// web: refresh-токен кладётся в HttpOnly cookie, скриптам страницы он недоступен.
    /// mobile: refresh-токен возвращается в теле ответа, приложение хранит его в Keychain/Keystore.
    /// </summary>
    [RegularExpression("^(web|mobile)$")]
    public string Client { get; init; } = "web";
}

public record RefreshRequest
{
    /// <summary>Только для мобильных клиентов. Браузер ничего не передаёт: токен берётся из cookie.</summary>
    [StringLength(200)]
    public string? RefreshToken { get; init; }
}
