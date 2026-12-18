using System.Globalization;

namespace Simulator.Core.History;

public readonly record struct TradeTick(decimal TimeSeconds, string Symbol, decimal Price, decimal Quantity);
