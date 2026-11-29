using System.Text;

using Microsoft.Extensions.Logging;

namespace Belarus.Launcher.Core.Logger;

/// <summary>
/// Перенаправляет <see cref="Console"/> в логгер. Нужен, потому что Steamworks.NET
/// по умолчанию глотает исключения из колбэков через Console.WriteLine, а у WinExe
/// консоли нет и сообщения бесследно исчезают.
/// </summary>
public sealed class LoggerTextWriter(ILogger logger, LogLevel level = LogLevel.Warning) : TextWriter
{
    private readonly object _syncRoot = new();
    private readonly StringBuilder _buffer = new();

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        if (value is '\r')
        {
            return;
        }

        if (value is '\n')
        {
            FlushLine();
            return;
        }

        lock (_syncRoot)
        {
            _buffer.Append(value);
        }
    }

    public override void Write(string? value)
    {
        if (value is null)
        {
            return;
        }

        foreach (var character in value)
        {
            Write(character);
        }
    }

    public override void WriteLine(string? value)
    {
        Write(value);
        Write('\n');
    }

    private void FlushLine()
    {
        string line;
        lock (_syncRoot)
        {
            line = _buffer.ToString();
            _buffer.Clear();
        }

        if (!string.IsNullOrWhiteSpace(line))
        {
            logger.Log(level, "Console: {Line}", line);
        }
    }
}
