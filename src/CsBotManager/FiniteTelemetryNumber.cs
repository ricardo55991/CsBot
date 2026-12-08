using System;
using System.Collections.Generic;
using System.Text.Json;

namespace CsBotManager;

/// <summary>
/// MACROFASE 2B.10.19.1 — FASE A: Normalizador e validador central de numeros finitos em telemetria TR.
/// Garante que NaN, +Infinity e -Infinity nunca alcancem JsonSerializer e nunca sejam convertidos
/// silenciosamente para zero.
/// </summary>
public static class FiniteTelemetryNumber
{
    public const string StatusFinite = "FINITE";
    public const string StatusRouteNotPrepared = "ROUTE_NOT_PREPARED";
    public const string StatusUnavailable = "UNAVAILABLE";
    public const string StatusNotApplicable = "NOT_APPLICABLE";
    public const string StatusNonFiniteRejected = "NON_FINITE_REJECTED";

    private static readonly JsonSerializerOptions SafeJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    /// <summary>
    /// Preserva exatamente qualquer double finito (incluindo negativos finitos e zero legitimo).
    /// Converte NaN / +Infinity / -Infinity exclusivamente para null.
    /// </summary>
    public static double? NormalizeDouble(double value) =>
        double.IsFinite(value) ? value : null;

    public static double? NormalizeDouble(double? value) =>
        value.HasValue && double.IsFinite(value.Value) ? value.Value : null;

    /// <summary>
    /// Preserva exatamente qualquer float finito (incluindo negativos finitos).
    /// Converte NaN / +Infinity / -Infinity exclusivamente para null.
    /// </summary>
    public static float? NormalizeFloat(float value) =>
        float.IsFinite(value) ? value : null;

    public static float? NormalizeFloat(float? value) =>
        value.HasValue && float.IsFinite(value.Value) ? value.Value : null;

    /// <summary>
    /// Normaliza a margem de orcamento temporal de rota TR:
    /// - Sem rota preparada -> (null, ROUTE_NOT_PREPARED) — nunca 0.0 nem -Infinity.
    /// - Rota preparada e valor finito (inclusive negativo finito) -> (valor, FINITE).
    /// - Rota preparada e valor ausente / nao finito -> (null, UNAVAILABLE).
    /// </summary>
    public static (double? Value, string Status) NormalizeBudgetMargin(double? rawValue, bool hasPreparedRoute)
    {
        if (!hasPreparedRoute)
            return (null, StatusRouteNotPrepared);

        if (rawValue.HasValue && double.IsFinite(rawValue.Value))
            return (rawValue.Value, StatusFinite);

        return (null, StatusUnavailable);
    }

    public static (double? Value, string Status) NormalizeBudgetMargin(double rawValue, bool hasPreparedRoute) =>
        NormalizeBudgetMargin((double?)rawValue, hasPreparedRoute);

    /// <summary>
    /// Valida o DTO completo antes da serializacao JSON. Qualquer campo float/double preenchido
    /// com valor nao finito (NaN, +Infinity, -Infinity) reprova a validacao e lista os campos afetados.
    /// </summary>
    public static bool TryValidateFiniteDto(TrSingleAuthorityTelemetryEvent? ev, out string[] nonFiniteFields)
    {
        if (ev == null)
        {
            nonFiniteFields = Array.Empty<string>();
            return false;
        }

        var invalid = new List<string>();
        CheckFloat(ev.StateConfidence, nameof(ev.StateConfidence), invalid);
        CheckFloat(ev.SectorConfidence, nameof(ev.SectorConfidence), invalid);
        CheckFloat(ev.SpotConfidence, nameof(ev.SpotConfidence), invalid);
        CheckFloat(ev.JointMargin, nameof(ev.JointMargin), invalid);
        CheckDouble(ev.BudgetMarginMs, nameof(ev.BudgetMarginMs), invalid);
        CheckDouble(ev.ElapsedAuthorityMs, nameof(ev.ElapsedAuthorityMs), invalid);
        CheckDouble(ev.DetourRatio, nameof(ev.DetourRatio), invalid);
        CheckDouble(ev.InitialNavDistance, nameof(ev.InitialNavDistance), invalid);
        CheckDouble(ev.RemainingNavDistance, nameof(ev.RemainingNavDistance), invalid);
        CheckDouble(ev.PhysicalDistanceToTarget, nameof(ev.PhysicalDistanceToTarget), invalid);
        CheckFloat(ev.SpeedAtTarget, nameof(ev.SpeedAtTarget), invalid);
        CheckDouble(ev.DwellDurationSeconds, nameof(ev.DwellDurationSeconds), invalid);
        CheckDouble(ev.MillisecondsWithoutMovementOwner, nameof(ev.MillisecondsWithoutMovementOwner), invalid);
        CheckDouble(ev.OccupancyDistanceUnits, nameof(ev.OccupancyDistanceUnits), invalid);

        nonFiniteFields = invalid.ToArray();
        return invalid.Count == 0;
    }

    /// <summary>
    /// Retorna copia sanitizada do evento com todos os valores nao finitos substituidos por null
    /// (preservando inteiramente quaisquer valores finitos, inclusive negativos).
    /// </summary>
    public static TrSingleAuthorityTelemetryEvent SanitizeEvent(TrSingleAuthorityTelemetryEvent ev)
    {
        if (ev == null) throw new ArgumentNullException(nameof(ev));

        double? budget = NormalizeDouble(ev.BudgetMarginMs);
        string budgetStatus = !string.IsNullOrWhiteSpace(ev.BudgetMarginStatus)
            ? (budget.HasValue ? ev.BudgetMarginStatus : (ev.BudgetMarginStatus == StatusRouteNotPrepared || ev.BudgetMarginStatus == StatusNotApplicable ? ev.BudgetMarginStatus : StatusUnavailable))
            : (budget.HasValue ? StatusFinite : StatusUnavailable);

        return ev with
        {
            StateConfidence = NormalizeFloat(ev.StateConfidence),
            SectorConfidence = NormalizeFloat(ev.SectorConfidence),
            SpotConfidence = NormalizeFloat(ev.SpotConfidence),
            JointMargin = NormalizeFloat(ev.JointMargin),
            BudgetMarginMs = budget,
            BudgetMarginStatus = budgetStatus,
            ElapsedAuthorityMs = NormalizeDouble(ev.ElapsedAuthorityMs),
            DetourRatio = NormalizeDouble(ev.DetourRatio),
            InitialNavDistance = NormalizeDouble(ev.InitialNavDistance),
            RemainingNavDistance = NormalizeDouble(ev.RemainingNavDistance),
            PhysicalDistanceToTarget = NormalizeDouble(ev.PhysicalDistanceToTarget),
            SpeedAtTarget = NormalizeFloat(ev.SpeedAtTarget),
            DwellDurationSeconds = NormalizeDouble(ev.DwellDurationSeconds),
            MillisecondsWithoutMovementOwner = NormalizeDouble(ev.MillisecondsWithoutMovementOwner),
            OccupancyDistanceUnits = NormalizeDouble(ev.OccupancyDistanceUnits),
        };
    }

    /// <summary>
    /// Serializa um DTO de telemetria validado como finito. Se contiver qualquer nao-finito antes
    /// ou falhar durante a serializacao, nunca lanca excecao para o chamador autoritativo quando
    /// usado via TrySerialize.
    /// </summary>
    public static bool TrySerialize(
        TrSingleAuthorityTelemetryEvent ev,
        JsonSerializerOptions? options,
        out string json,
        out string? errorReason)
    {
        if (!TryValidateFiniteDto(ev, out string[] badFields))
        {
            json = string.Empty;
            errorReason = "NON_FINITE_FIELDS:" + string.Join(",", badFields);
            return false;
        }

        try
        {
            json = JsonSerializer.Serialize(ev, options ?? SafeJsonOptions);
            errorReason = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or NotSupportedException)
        {
            json = string.Empty;
            errorReason = $"SERIALIZATION_EXCEPTION:{ex.GetType().Name}";
            return false;
        }
    }

    private static void CheckDouble(double? v, string name, List<string> invalid)
    {
        if (v.HasValue && !double.IsFinite(v.Value))
            invalid.Add(name);
    }

    private static void CheckFloat(float? v, string name, List<string> invalid)
    {
        if (v.HasValue && !float.IsFinite(v.Value))
            invalid.Add(name);
    }
}
