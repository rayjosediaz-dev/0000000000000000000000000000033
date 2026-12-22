using System;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace UABEAvalonia.BoneEditor
{
    public readonly record struct BonePose(Vector3 Position, Quaternion Rotation, Vector3 Scale)
    {
        public bool IsFinite =>
            Finite(Position) && Finite(Scale) &&
            float.IsFinite(Rotation.X) && float.IsFinite(Rotation.Y) &&
            float.IsFinite(Rotation.Z) && float.IsFinite(Rotation.W);

        private static bool Finite(Vector3 value) =>
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    /// <summary>
    /// Intérprete local y determinista. Cada frase debe describir una sola
    /// operación explícita sobre el hueso seleccionado. No interpreta código.
    /// </summary>
    public static class BoneCommands
    {
        public const string Help = "Selecciona un hueso. Ejemplos: mueve en el eje Y 0,2 unidades; " +
            "fija la posición X a 1; gira alrededor del eje Z 15 grados; " +
            "escala uniformemente por 1,2; fija la escala X a 1.";

        private const string Number = @"(?<n>[+-]?(?:\d+(?:[.,]\d+)?|[.,]\d+))";
        private const string Axis = @"(?<axis>[xyz])";
        private const string ScaleAxis = @"(?<axis>xyz|uniformemente|todos los ejes|[xyz])";
        private const string AxisPrefix = @"(?:(?:en|sobre|alrededor de|alrededor del)\s+)?(?:el\s+)?(?:eje\s+)?";
        private static readonly (string Pattern, string Action)[] Rules =
        {
            ($@"^(?:mueve|mover|desplaza|desplazar|traslada|aumenta la posicion|ajusta la posicion)\s+(?:el hueso\s+)?{AxisPrefix}{Axis}\s+(?:(?:en|por)\s+)?{Number}(?:\s+unidades?)?$", "move"),
            ($@"^(?:fija|establece|cambia|pon)\s+(?:la\s+)?posicion\s+{AxisPrefix}{Axis}\s+(?:a\s+|en\s+|=\s*)?{Number}(?:\s+unidades?)?$", "position"),
            ($@"^(?:gira|girar|rota|rotar|aplica un giro)\s+(?:el hueso\s+)?{AxisPrefix}{Axis}\s+(?:(?:en|por)\s+)?{Number}(?:\s*(?:grados?|°))?$", "rotate"),
            ($@"^(?:escala|escalar|multiplica la escala|multiplica el tamano)\s+{AxisPrefix}{ScaleAxis}\s+(?:(?:por|en)\s+)?{Number}$", "multiply"),
            ($@"^(?:fija|establece|cambia|pon)\s+(?:la\s+)?escala\s+{AxisPrefix}{ScaleAxis}\s+(?:a\s+|en\s+|=\s*)?{Number}$", "scale")
        };

        public static bool TryPreviewSeries(string? instructions, BonePose current, out BonePose result, out string explanation)
        {
            result = current;
            explanation = Help;
            if (string.IsNullOrWhiteSpace(instructions) || instructions.Length > 300) return false;
            string[] parts = instructions.Split(';', StringSplitOptions.TrimEntries);
            if (parts.Length > 10) { explanation = "Máximo de 10 operaciones."; return false; }
            BonePose candidate = current;
            var messages = new System.Collections.Generic.List<string>();
            foreach (string part in parts)
            {
                if (!TryPreview(part, candidate, out var next, out var message))
                { explanation = message; return false; }
                candidate = next;
                messages.Add(message);
            }
            result = candidate;
            explanation = string.Join(" ", messages);
            return true;
        }

        public static bool TryPreview(string? instruction, BonePose current, out BonePose result,
            out string explanation)
        {
            result = current;
            explanation = Help;
            if (!current.IsFinite || string.IsNullOrWhiteSpace(instruction) || instruction.Length > 300)
                return false;

            string normalized = Normalize(instruction);
            foreach (var rule in Rules)
            {
                var match = Regex.Match(normalized, rule.Pattern, RegexOptions.CultureInvariant);
                if (!match.Success)
                    continue;
                if (!float.TryParse(match.Groups["n"].Value.Replace(',', '.'),
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value))
                {
                    explanation = "El número no es válido o está fuera del rango.";
                    return false;
                }

                string axis = match.Groups["axis"].Value;
                bool all = axis.Length > 1;
                Vector3 vectorAxis = axis switch
                {
                    "x" => Vector3.UnitX,
                    "y" => Vector3.UnitY,
                    "z" => Vector3.UnitZ,
                    _ => Vector3.One
                };
                string axisLabel = all ? "XYZ" : axis.ToUpperInvariant();
                string number = value.ToString("G9", CultureInfo.InvariantCulture);
                BonePose candidate;
                switch (rule.Action)
                {
                    case "move":
                        candidate = current with { Position = current.Position + vectorAxis * value };
                        explanation = $"Desplazamiento local {axisLabel}: {number} unidades.";
                        break;
                    case "position":
                        candidate = current with { Position = ReplaceAxis(current.Position, axis, value) };
                        explanation = $"Posición local {axisLabel} = {number}.";
                        break;
                    case "rotate":
                        if (current.Rotation.LengthSquared() < 1e-12f ||
                            !float.IsFinite(current.Rotation.LengthSquared()))
                        {
                            explanation = "La rotación original no es un cuaternión válido.";
                            return false;
                        }
                        float radians = (value % 360f) * (MathF.PI / 180f);
                        var delta = Quaternion.CreateFromAxisAngle(vectorAxis, radians);
                        candidate = current with
                        {
                            Rotation = Quaternion.Normalize(Quaternion.Multiply(current.Rotation, delta))
                        };
                        // A zero-turn or exact full revolution need not rewrite the quaternion.
                        if (radians == 0) candidate = current;
                        explanation = $"Giro relativo alrededor del eje propio {axisLabel}: {number}°.";
                        break;
                    default:
                        if (value <= 0)
                        {
                            explanation = "La escala o el factor debe ser mayor que cero.";
                            return false;
                        }
                        if (rule.Action == "multiply")
                        {
                            var factors = all ? new Vector3(value) : ReplaceAxis(Vector3.One, axis, value);
                            candidate = current with { Scale = current.Scale * factors };
                            explanation = $"Escala local {axisLabel} × {number}.";
                        }
                        else
                        {
                            candidate = current with { Scale = all ? new Vector3(value) : ReplaceAxis(current.Scale, axis, value) };
                            explanation = $"Escala local {axisLabel} = {number}.";
                        }
                        if ((all || axis == "x") && candidate.Scale.X == 0 ||
                            (all || axis == "y") && candidate.Scale.Y == 0 ||
                            (all || axis == "z") && candidate.Scale.Z == 0)
                        {
                            explanation = "El resultado de escala se aproxima a cero y no se aplicará.";
                            return false;
                        }
                        break;
                }

                if (!candidate.IsFinite)
                {
                    explanation = "La transformación produce valores fuera del rango.";
                    return false;
                }
                result = candidate;
                return true;
            }
            return false;
        }

        private static Vector3 ReplaceAxis(Vector3 vector, string axis, float value) => axis switch
        {
            "x" => new Vector3(value, vector.Y, vector.Z),
            "y" => new Vector3(vector.X, value, vector.Z),
            "z" => new Vector3(vector.X, vector.Y, value),
            _ => throw new ArgumentException("Eje no válido.")
        };

        private static string Normalize(string input)
        {
            StringBuilder builder = new StringBuilder();
            foreach (char ch in input.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    builder.Append(ch);
            return Regex.Replace(builder.ToString(), @"\s+", " ").TrimEnd('.');
        }
    }
}
