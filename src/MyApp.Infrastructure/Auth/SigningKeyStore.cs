using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace MyApp.Infrastructure.Auth;

/// <summary>
/// Ключи подписи JWT (ECDSA P-256, алгоритм ES256).
///
/// Зачем асимметрия. Раньше токены читались общим ключом Data Protection: любой сервис с этим ключом мог не только
/// проверять токены, но и выпускать их на любого пользователя. Теперь приватный ключ есть только здесь, а остальным
/// сервисам отдаётся публичная часть (JWKS): они могут проверять подпись, подделать токен не могут.
///
/// Ротация. В каталоге лежат файлы *.pem. Подписывает последний по имени (например 2026-12.pem), проверять можно
/// любым. Чтобы сменить ключ: положить новый файл с более поздним именем, перезапустить MyApp, через
/// AccessTokenMinutes удалить старый файл.
/// </summary>
public sealed class SigningKeyStore : IDisposable
{
    private const string P256Oid = "1.2.840.10045.3.1.7";

    private readonly List<ECDsa> _owned = [];

    /// <summary>Ключ, которым подписываются новые токены.</summary>
    public SigningCredentials Signing { get; }

    /// <summary>Все ключи, которыми можно проверить подпись (для самого MyApp).</summary>
    public IReadOnlyList<SecurityKey> ValidationKeys { get; }

    /// <summary>Публичные ключи в формате JWK для /.well-known/jwks.json (приватной части здесь нет).</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> Jwks { get; }

    public SigningKeyStore(IOptions<AuthOptions> options, IHostEnvironment env, ILogger<SigningKeyStore> log)
    {
        var keys = new List<ECDsaSecurityKey>();
        var directory = options.Value.KeysDirectory;

        if (!string.IsNullOrWhiteSpace(directory))
        {
            if (!Directory.Exists(directory))
                throw new InvalidOperationException($"Auth:KeysDirectory: каталог «{directory}» не существует.");

            foreach (var file in Directory.GetFiles(directory, "*.pem").OrderBy(f => f, StringComparer.Ordinal))
            {
                WarnIfReadableByOthers(file, log);

                var ecdsa = ECDsa.Create();
                _owned.Add(ecdsa);
                try { ecdsa.ImportFromPem(File.ReadAllText(file)); }
                catch (Exception e) when (e is CryptographicException or ArgumentException)
                {
                    throw new InvalidOperationException($"Не удалось прочитать ключ {file}: {e.Message}", e);
                }

                if (ecdsa.ExportParameters(false).Curve.Oid?.Value != P256Oid)
                    throw new InvalidOperationException($"Ключ {file} не на кривой P-256 (prime256v1).");

                keys.Add(new ECDsaSecurityKey(ecdsa) { KeyId = KeyId(ecdsa) });
            }

            if (keys.Count == 0)
                throw new InvalidOperationException($"В каталоге {directory} нет ключей *.pem.");
        }
        else if (env.IsDevelopment() || env.IsEnvironment("Testing"))
        {
            // Временный ключ: после перезапуска все токены станут недействительны. Для разработки и тестов этого достаточно.
            var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            _owned.Add(ecdsa);
            keys.Add(new ECDsaSecurityKey(ecdsa) { KeyId = KeyId(ecdsa) });
            log.LogWarning("Auth:KeysDirectory не задан: создан временный ключ подписи (только для разработки)");
        }
        else
        {
            // Закрыто по умолчанию: без ключа приложение не запускается, а не выдаёт токены неизвестно чем.
            throw new InvalidOperationException(
                "Не задан Auth:KeysDirectory. Создайте ключ: " +
                "openssl ecparam -name prime256v1 -genkey -noout -out <каталог>/2026-11.pem (chmod 600) и задайте Auth__KeysDirectory.");
        }

        Signing = new SigningCredentials(keys[^1], SecurityAlgorithms.EcdsaSha256);
        ValidationKeys = keys;
        Jwks = keys.Select(PublicJwk).ToList();
    }

    /// <summary>Идентификатор ключа (kid): по нему сервис выбирает, каким ключом проверять подпись.</summary>
    private static string KeyId(ECDsa ecdsa)
    {
        var p = ecdsa.ExportParameters(false);
        return Base64UrlEncoder.Encode(SHA256.HashData([.. p.Q.X!, .. p.Q.Y!]))[..16];
    }

    private static IReadOnlyDictionary<string, string> PublicJwk(ECDsaSecurityKey key)
    {
        var p = key.ECDsa.ExportParameters(false);   // false: приватная часть не выгружается
        return new Dictionary<string, string>
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["x"] = Base64UrlEncoder.Encode(p.Q.X!),
            ["y"] = Base64UrlEncoder.Encode(p.Q.Y!),
            ["kid"] = key.KeyId,
            ["use"] = "sig",
            ["alg"] = SecurityAlgorithms.EcdsaSha256
        };
    }

    /// <summary>Файл с приватным ключом не должен читаться другими пользователями системы (должно быть chmod 600).</summary>
    private static void WarnIfReadableByOthers(string file, ILogger log)
    {
        if (OperatingSystem.IsWindows()) return;

        var mode = File.GetUnixFileMode(file);
        if ((mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) != 0)
            log.LogWarning("Файл ключа {File} доступен другим пользователям ({Mode}): выполните chmod 600", file, mode);
    }

    public void Dispose()
    {
        foreach (var key in _owned) key.Dispose();
    }
}
