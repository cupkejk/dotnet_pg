using System.Text;

namespace Ledger.Cli;

/// <summary>
/// Wallet passwords: taken from PARKING_PASSWORD_&lt;USER&gt; (scripts, demo) or
/// typed by the user without echo.
/// </summary>
public static class Passwords
{
    public static string EnvironmentVariable(string user) => $"PARKING_PASSWORD_{user.Trim().ToUpperInvariant()}";

    public static string Get(string user, bool confirm = false)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable(user));
        if (!string.IsNullOrEmpty(fromEnvironment))
            return fromEnvironment;

        if (Console.IsInputRedirected)
            throw new CliException($"no password for '{user}': type it interactively or set {EnvironmentVariable(user)}");

        var password = Read($"password for {user}: ");
        if (confirm && Read($"repeat password for {user}: ") != password)
            throw new CliException("passwords do not match");
        return password;
    }

    private static string Read(string prompt)
    {
        Console.Error.Write(prompt);
        var text = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0)
                    text.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar))
                text.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        return text.ToString();
    }
}
