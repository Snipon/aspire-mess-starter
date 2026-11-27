using System.Text.RegularExpressions;

namespace Nop.Plugin.Misc.Headless.Services;

/// <summary>
/// The fake card processor: validates the card like a real form would and then decides with fixed test numbers.
/// No card data is stored; the order only keeps the last four digits in its payment reference.
///
///   4242 4242 4242 4242   approved (any other valid number too)
///   4000 0000 0000 0002   declined: card_declined
///   4000 0000 0000 9995   declined: insufficient_funds
///   4000 0000 0000 0069   declined: expired_card
/// </summary>
public static partial class FakeCard
{
    private static readonly Dictionary<string, (string Code, string Message)> Declines = new()
    {
        ["4000000000000002"] = ("card_declined", "The card was declined."),
        ["4000000000009995"] = ("insufficient_funds", "The card has insufficient funds."),
        ["4000000000000069"] = ("expired_card", "The card has expired."),
    };

    /// <summary>Field errors keyed by field name (number, expiry, cvc); empty when the card is well-formed.</summary>
    public static Dictionary<string, string> Validate(string number, int expMonth, int expYear, string cvc, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var errors = new Dictionary<string, string>();
        if (!CardNumber().IsMatch(number) || !Luhn(number))
        {
            errors["number"] = "Enter a valid card number.";
        }

        var currentMonth = now.Year * 12 + now.Month;
        if (expMonth is < 1 or > 12 || (long)expYear * 12 + expMonth < currentMonth)
        {
            errors["expiry"] = "Enter an expiry date that is not in the past.";
        }

        if (!Cvc().IsMatch(cvc))
        {
            errors["cvc"] = "Enter the 3 or 4 digit security code.";
        }

        return errors;
    }

    /// <summary>(code, message) when the processor declines the (valid) card, otherwise null.</summary>
    public static (string Code, string Message)? Decline(string number) =>
        Declines.TryGetValue(number, out var decline) ? decline : null;

    public static string Normalize(string number) => Separators().Replace(number, string.Empty);

    private static bool Luhn(string number)
    {
        var sum = 0;
        var doubled = false;
        for (var i = number.Length - 1; i >= 0; i--)
        {
            var digit = number[i] - '0';
            if (doubled && (digit *= 2) > 9)
            {
                digit -= 9;
            }

            sum += digit;
            doubled = !doubled;
        }

        return sum % 10 == 0;
    }

    [GeneratedRegex(@"^[0-9]{13,19}\z")]
    private static partial Regex CardNumber();

    [GeneratedRegex(@"^[0-9]{3,4}\z")]
    private static partial Regex Cvc();

    [GeneratedRegex(@"[\s-]+")]
    private static partial Regex Separators();
}
