using System.Diagnostics;
using Simulator.Core.Replay;

namespace Simulator.Core.Tests.References;

internal static class ReferenceXz
{
    // Оставляем место для заголовков и выравнивания 100 000 обычных файлов.
    internal const long MaxTarBytes = (4L << 30) + (100_000L * 1024) + 1024;

    internal static void Transform(Stream input, Stream output, bool decompress, long limit = MaxTarBytes)
    {
        var start = new ProcessStartInfo(Executable())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Remove("XZ_DEFAULTS");
        start.Environment.Remove("XZ_OPT");
        start.ArgumentList.Add("--format=xz");
        start.ArgumentList.Add("--threads=1");
        start.ArgumentList.Add("--stdout");
        start.ArgumentList.Add("--memlimit-decompress=64MiB");
        start.ArgumentList.Add(decompress ? "--decompress" : "-6");

        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить XZ Utils.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var registration = timeout.Token.Register(() => Stop(process));
        var error = process.StandardError.ReadToEndAsync();
        var send = SendAsync(input, process.StandardInput.BaseStream);
        try
        {
            using var source = process.StandardOutput.BaseStream;
            var buffer = new byte[81920];
            int read;
            while ((read = source.Read(buffer)) != 0)
            {
                limit -= read;
                if (limit < 0)
                {
                    throw new InvalidDataException("Поток превышает допустимый размер.");
                }

                output.Write(buffer, 0, read);
            }

            process.WaitForExit();
            if (process.ExitCode != 0 || timeout.IsCancellationRequested)
            {
                throw new InvalidDataException($"Ошибка XZ Utils: {error.GetAwaiter().GetResult().Trim()}");
            }

            send.GetAwaiter().GetResult();
        }
        finally
        {
            Stop(process);
            try
            {
                send.GetAwaiter().GetResult();
            }
            catch (IOException) when (process.HasExited)
            {
                // При ошибке декодер может раньше закрыть входной поток. Сохраняем исходную ошибку.
            }
        }
    }

    private static async Task SendAsync(Stream input, Stream pipe)
    {
        using (pipe)
        {
            await input.CopyToAsync(pipe);
        }
    }

    private static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
        }
    }

    private static string Executable()
    {
        if (OperatingSystem.IsWindows())
        {
            var bundled = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Git", "mingw64", "bin", "xz.exe");
            if (File.Exists(bundled))
            {
                return bundled;
            }
        }

        return "xz";
    }
}
