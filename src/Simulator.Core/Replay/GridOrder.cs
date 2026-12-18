using System.Globalization;

namespace Simulator.Core.Replay;

internal readonly record struct GridOrder(double RawPrice, double Price, double Quantity, bool Rejected, double Allocation);
