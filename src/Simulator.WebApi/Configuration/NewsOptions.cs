namespace Simulator.WebApi.Configuration;

internal sealed class NewsOptions
{
    public bool? CacheEnabled { get; set; }
    public int RequestSeconds { get; set; }
    public int OperationSeconds { get; set; }
    public int ResponseBytes { get; set; }
    public int Pages { get; set; }
    public int Parallelism { get; set; }
    public int Items { get; set; }
    public int ModelItems { get; set; }
    public int ContextHours { get; set; }
    public int Sources { get; set; }

    internal bool Valid => CacheEnabled.HasValue && RequestSeconds > 0 && OperationSeconds >= RequestSeconds &&
        OperationSeconds <= 3600 && ResponseBytes is > 0 and <= 16777216 &&
        Pages is > 0 and <= 10000 && Parallelism is > 0 and <= 32 && Items is > 0 and <= 100000 &&
        ModelItems is > 0 and <= 500 && ModelItems <= Items && ContextHours is > 0 and <= 8760 &&
        Sources is > 0 and <= 1000;
}
