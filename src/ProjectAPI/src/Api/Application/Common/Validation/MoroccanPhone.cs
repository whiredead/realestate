namespace ProjectAPI.Api.Application.Common.Validation;

/// <summary>
/// One rule for every phone number the platform stores: a Moroccan number,
/// written 0612345678, +212612345678 or 00212612345678 (spaces, dots and dashes
/// allowed). Mobiles start with 6 or 7, landlines with 5.
/// </summary>
public static class MoroccanPhone
{
    public const string Message = "Numéro de téléphone marocain invalide (ex. 0612345678 ou +212 6 12 34 56 78).";

    private static readonly System.Text.RegularExpressions.Regex Pattern =
        new(@"^(?:0|\+212|00212)[5-7]\d{8}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var compact = value.Replace(" ", "").Replace(".", "").Replace("-", "").Replace("(", "").Replace(")", "");
        return Pattern.IsMatch(compact);
    }

    /// <summary>A required Moroccan number.</summary>
    public static IRuleBuilderOptions<T, string?> MoroccanPhoneNumber<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(IsValid).WithMessage(Message);

    /// <summary>An optional number: empty passes, anything else must be Moroccan.</summary>
    public static IRuleBuilderOptions<T, string?> OptionalMoroccanPhoneNumber<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(v => string.IsNullOrWhiteSpace(v) || IsValid(v)).WithMessage(Message);
}
