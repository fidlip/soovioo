using System.Text.Json;

namespace Soovioo.Api.Backoffice;

/// <summary>The app's command line, for what an instance without the
/// backoffice needs done by hand (a self-hosted school's first start, the
/// e2e tests):
/// <code>dotnet Soovioo.Api.dll create-school --name "ZŠ Lesní" --admin-email reditel@zslesni.cz
///   --admin-last-name Nováková [--slug zs-lesni] [--type Secondary] [--izo …] [--red-izo …]
///   [--admin-first-name Jana] [--admin-username spravce] [--admin-password …]</code>
/// Without a password the admin gets an invitation. Prints the answer of
/// <see cref="SchoolCommands.CreateAsync"/> (JSON); exit code 1 when refused.</summary>
public static class SchoolCli
{
    public const string CreateSchool = "create-school";

    public static bool IsCommand(string[] args) => args.Length > 0 && args[0] == CreateSchool;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        var options = new Dictionary<string, string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
            {
                await Console.Error.WriteLineAsync($"Unexpected argument {args[i]}.");
                return 2;
            }
            options[args[i][2..]] = args[++i];
        }
        var payload = JsonSerializer.SerializeToElement(new
        {
            name = options.GetValueOrDefault("name"),
            slug = options.GetValueOrDefault("slug"),
            type = options.GetValueOrDefault("type"),
            izo = options.GetValueOrDefault("izo"),
            redIzo = options.GetValueOrDefault("red-izo"),
            admin = new
            {
                email = options.GetValueOrDefault("admin-email"),
                firstName = options.GetValueOrDefault("admin-first-name"),
                lastName = options.GetValueOrDefault("admin-last-name"),
            },
        });
        using var scope = services.CreateScope();
        var answer = await scope.ServiceProvider.GetRequiredService<SchoolCommands>().CreateAsync(
            payload, options.GetValueOrDefault("admin-username"), options.GetValueOrDefault("admin-password"));
        await (answer.StatusCode == StatusCodes.Status200OK ? Console.Out : Console.Error).WriteLineAsync(answer.Json);
        return answer.StatusCode == StatusCodes.Status200OK ? 0 : 1;
    }
}
