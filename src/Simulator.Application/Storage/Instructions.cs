namespace Simulator.Application.Storage;

internal sealed class Instructions(string image, string archive)
{
    public string Pin()
    {
        var hash = ResearchStore.Hash(File.ReadAllText(image));
        Read(hash);
        return hash;
    }

    public string Read(string hash)
    {
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
        {
            throw new InvalidDataException();
        }

        Directory.CreateDirectory(archive);
        var path = Path.Combine(archive, hash);
        if (File.Exists(path) && File.ReadAllText(path) is var copy && ResearchStore.Hash(copy) == hash)
        {
            return copy;
        }

        var source = File.ReadAllText(image);
        if (ResearchStore.Hash(source) != hash)
        {
            throw new InvalidDataException();
        }

        var temp = path + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, source);
        File.Move(temp, path, true);
        return source;
    }
}
