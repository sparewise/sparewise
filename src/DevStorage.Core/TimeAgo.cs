namespace DevStorage.Core;

/// <summary>"1 month", "3 months": the one place the unit is pluralised.</summary>
public static class TimeAgo
{
    public static string Count(int n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";
}
