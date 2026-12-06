using DinoTranslator.Server.Auth;
using DinoTranslator.Shared;
using DinoTranslator.Shared.Auth;

namespace DinoTranslator.Server.Cli;

/// <summary>
/// Comando <c>users</c>, executado no próprio servidor: cria contas (mesmo com o cadastro
/// fechado), ativa o plano Plus e suspende contas.
/// </summary>
public sealed class UserCommands(UserAdministration admin, TextWriter output, ISecretReader secrets)
{
    public const string Usage = """
        Uso:
          users add <usuario> --nome "<nome de exibição>" --idioma pt-BR|en-US|uk-UA|ru-RU|es-ES [--genero masculino|feminino]
          users list
          users reset-password <usuario>
          users unlock <usuario>
          users remove <usuario>
          users plan <usuario> plus|pro [--dias N] (sem --dias: sem prazo; renovar soma ao que resta)
          users plan <usuario> gratis
          users plan <prefixo>* plus|pro|gratis    (todas as contas que começam com o prefixo, 3+ letras)
          users disable <usuario>                  (suspende e encerra as sessões)
          users enable <usuario>
          users creditos <usuario> <N>             (pacote extra de N créditos da assistente para este mês)
          users assistente <usuario>                       (consumo da assistente deste mês)
        """;

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        try
        {
            return args switch
            {
                ["add", var userName, .. var options] => await AddAsync(userName, options, cancellationToken),
                ["list"] => await ListAsync(cancellationToken),
                ["reset-password", var userName] => await ResetPasswordAsync(userName, cancellationToken),
                ["unlock", var userName] => await UnlockAsync(userName, cancellationToken),
                ["remove", var userName] => await RemoveAsync(userName, cancellationToken),
                ["plan", var prefix, var plan] when prefix.EndsWith('*') && ParsePlan(plan) is { } parsed =>
                    await PlanPrefixAsync(prefix[..^1], parsed, cancellationToken),
                ["plan", var userName, var plan] when ParsePlan(plan) is { } parsed => await PlanAsync(userName, parsed, null, cancellationToken),
                ["plan", var userName, var plan, "--dias", var days] when ParsePlan(plan) is { } parsed && parsed != AccountPlan.Free && int.TryParse(days, out var n) =>
                    await PlanAsync(userName, parsed, n, cancellationToken),
                ["plan", var userName, "gratis"] => await PlanAsync(userName, AccountPlan.Free, null, cancellationToken),
                ["disable", var userName] => await DisableAsync(userName, cancellationToken),
                ["enable", var userName] => await EnableAsync(userName, cancellationToken),
                ["creditos", var userName, var credits] when int.TryParse(credits, out var n) => await CreditsAsync(userName, n, cancellationToken),
                ["assistente", var userName] => await AssistantUsageAsync(userName, cancellationToken),
                _ => PrintUsage(),
            };
        }
        catch (UserAdministrationException ex)
        {
            await output.WriteLineAsync($"Erro: {ex.Message}");
            return 1;
        }
    }

    private async Task<int> AddAsync(string userName, string[] options, CancellationToken cancellationToken)
    {
        if (!TryParseOptions(options, out var values))
        {
            return PrintUsage();
        }

        var displayName = values.GetValueOrDefault("--nome");
        var language = values.GetValueOrDefault("--idioma");
        if (displayName is null || language is null)
        {
            return PrintUsage();
        }

        var gender = values.GetValueOrDefault("--genero") switch
        {
            null => Gender.Unspecified,
            "masculino" => Gender.Male,
            "feminino" => Gender.Female,
            _ => (Gender?)null,
        };
        if (gender is null)
        {
            return PrintUsage();
        }

        var password = ReadNewPassword();
        if (password is null)
        {
            await output.WriteLineAsync("Erro: as senhas não conferem.");
            return 1;
        }

        var user = await admin.CreateAsync(new NewUser(userName, displayName, language, gender.Value, password), cancellationToken);
        await output.WriteLineAsync($"Conta \"{user.UserName}\" criada.");
        return 0;
    }

    private async Task<int> ListAsync(CancellationToken cancellationToken)
    {
        var users = await admin.ListAsync(cancellationToken);
        if (users.Count == 0)
        {
            await output.WriteLineAsync("Nenhuma conta criada.");
        }
        foreach (var user in users)
        {
            var locked = user.LockoutEndUtc is not null ? " · bloqueada" : string.Empty;
            var disabled = user.DisabledAtUtc is not null ? " · suspensa" : string.Empty;
            var plan = user.Plan != AccountPlan.Free
                ? $" · {PlanName(user.Plan)}" + (user.PlanExpiresAtUtc is { } until ? $" até {until:yyyy-MM-dd}" : string.Empty)
                : " · grátis";
            await output.WriteLineAsync($"{user.UserName} · {user.DisplayName} · {user.Language}{plan}{locked}{disabled}");
        }
        return 0;
    }

    private async Task<int> ResetPasswordAsync(string userName, CancellationToken cancellationToken)
    {
        var password = ReadNewPassword();
        if (password is null)
        {
            await output.WriteLineAsync("Erro: as senhas não conferem.");
            return 1;
        }

        await admin.ResetPasswordAsync(userName, password, cancellationToken);
        await output.WriteLineAsync("Senha trocada. Todas as sessões foram encerradas.");
        return 0;
    }

    private async Task<int> UnlockAsync(string userName, CancellationToken cancellationToken)
    {
        await admin.UnlockAsync(userName, cancellationToken);
        await output.WriteLineAsync("Conta desbloqueada.");
        return 0;
    }

    private async Task<int> RemoveAsync(string userName, CancellationToken cancellationToken)
    {
        await admin.RemoveAsync(userName, cancellationToken);
        await output.WriteLineAsync("Conta removida.");
        return 0;
    }

    private async Task<int> PlanAsync(string userName, AccountPlan plan, int? days, CancellationToken cancellationToken)
    {
        var user = await admin.SetPlanAsync(userName, plan, days, cancellationToken);
        await output.WriteLineAsync(user.Plan != AccountPlan.Free
            ? $"{PlanName(user.Plan)} ativo para \"{user.UserName}\"" + (user.PlanExpiresAtUtc is { } until ? $" até {until:yyyy-MM-dd HH:mm} UTC." : ", sem prazo.")
            : $"\"{user.UserName}\" voltou ao plano grátis.");
        return 0;
    }

    private async Task<int> PlanPrefixAsync(string prefix, AccountPlan plan, CancellationToken cancellationToken)
    {
        var changed = await admin.SetPlanByPrefixAsync(prefix, plan, cancellationToken);
        await output.WriteLineAsync($"{changed} conta(s) com o prefixo \"{prefix}\" agora no plano {(plan != AccountPlan.Free ? PlanName(plan) + ", sem prazo" : "grátis")}.");
        return 0;
    }

    private static AccountPlan? ParsePlan(string value) => value switch
    {
        "plus" => AccountPlan.Plus,
        "pro" => AccountPlan.Pro,
        "gratis" => AccountPlan.Free,
        _ => null,
    };

    private static string PlanName(AccountPlan plan) => plan == AccountPlan.Pro ? "Pro" : "Plus";

    private async Task<int> DisableAsync(string userName, CancellationToken cancellationToken)
    {
        await admin.DisableAsync(userName, cancellationToken);
        await output.WriteLineAsync("Conta suspensa. Todas as sessões foram encerradas.");
        return 0;
    }

    private async Task<int> EnableAsync(string userName, CancellationToken cancellationToken)
    {
        await admin.EnableAsync(userName, cancellationToken);
        await output.WriteLineAsync("Conta reativada.");
        return 0;
    }

    private async Task<int> CreditsAsync(string userName, int credits, CancellationToken cancellationToken)
    {
        var extra = await admin.GrantAssistantCreditsAsync(userName, credits, cancellationToken);
        await output.WriteLineAsync($"{credits} crédito(s) da assistente a mais para este mês ({extra} extra no total).");
        return 0;
    }

    private async Task<int> AssistantUsageAsync(string userName, CancellationToken cancellationToken)
    {
        var rows = await admin.AssistantUsageAsync(userName, cancellationToken);
        if (rows.Count == 0)
        {
            await output.WriteLineAsync("Nenhum uso da assistente neste mês.");
        }
        foreach (var (feature, uses, failures, cost, average) in rows)
        {
            await output.WriteLineAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{feature} · {uses} uso(s) · {failures} falha(s) · US$ {cost / 1_000_000m:0.0000} · {average} ms em média"));
        }
        return 0;
    }

    private string? ReadNewPassword()
    {
        var password = secrets.ReadSecret("Senha: ");
        if (!secrets.IsInteractive)
        {
            return password;
        }
        return password == secrets.ReadSecret("Confirme a senha: ") ? password : null;
    }

    private int PrintUsage()
    {
        output.WriteLine(Usage);
        return 2;
    }

    private static bool TryParseOptions(string[] options, out Dictionary<string, string> values)
    {
        values = [];
        if (options.Length % 2 != 0)
        {
            return false;
        }
        for (var i = 0; i < options.Length; i += 2)
        {
            if (!options[i].StartsWith("--", StringComparison.Ordinal) || !values.TryAdd(options[i], options[i + 1]))
            {
                return false;
            }
        }
        return true;
    }
}
