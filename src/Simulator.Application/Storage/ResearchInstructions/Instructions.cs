namespace Simulator.Application.Storage.ResearchInstructions;

internal sealed class Instructions(string image, string archive) : IInstructions
{
    public async Task<string> Pin(CancellationToken token = default)
    {
        var source = await File.ReadAllTextAsync(image, token);
        var hash = ResearchProtocol.Hash(source);
        Directory.CreateDirectory(archive);
        var path = Path.Combine(archive, hash);
        if (!File.Exists(path) || ResearchProtocol.Hash(await File.ReadAllTextAsync(path, token)) != hash)
        {
            var temp = path + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllTextAsync(temp, source, token);
                File.Move(temp, path, true);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        return hash;
    }

    public async Task<string> ReadAsync(string hash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
        {
            throw new InvalidDataException();
        }

        Directory.CreateDirectory(archive);
        var path = Path.Combine(archive, hash);
        if (File.Exists(path))
        {
            var copy = await File.ReadAllTextAsync(path, token);
            if (ResearchProtocol.Hash(copy) == hash)
            {
                return copy;
            }
        }

        var source = await File.ReadAllTextAsync(image, token);
        if (ResearchProtocol.Hash(source) != hash)
        {
            throw new InvalidDataException();
        }

        var temp = path + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, source, token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }

        return source;
    }
}
