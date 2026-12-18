using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace Simulator.WebApi.Controllers;

internal sealed partial class ResearchController
{
    public sealed record Receipt(string Ticket, long Version, bool Signal);
}
