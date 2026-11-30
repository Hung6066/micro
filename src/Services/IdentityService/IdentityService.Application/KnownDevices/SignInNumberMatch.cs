using System.Security.Cryptography;

namespace His.Hope.IdentityService.Application.KnownDevices;

public sealed record SignInNumberChoices(int CorrectNumber, IReadOnlyList<int> Choices);

/// <summary>
/// Number matching for "Có phải bạn không?": the signing-in browser shows one two-digit
/// number, the trusted device must pick it among three. The decoys are distinct from the
/// correct number and from each other, and the order is shuffled.
/// </summary>
public static class SignInNumberMatch
{
    public const int Min = 10;
    public const int Max = 99;
    public const int ChoiceCount = 3;

    public static SignInNumberChoices Generate()
    {
        var correct = RandomNumberGenerator.GetInt32(Min, Max + 1);
        var choices = new List<int>(ChoiceCount) { correct };
        while (choices.Count < ChoiceCount)
        {
            var decoy = RandomNumberGenerator.GetInt32(Min, Max + 1);
            if (!choices.Contains(decoy))
                choices.Add(decoy);
        }

        // Fisher-Yates with a cryptographic source so the position of the correct number
        // says nothing.
        for (var i = choices.Count - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (choices[i], choices[j]) = (choices[j], choices[i]);
        }

        return new(correct, choices);
    }
}
