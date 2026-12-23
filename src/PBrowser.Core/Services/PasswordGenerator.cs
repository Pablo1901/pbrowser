using System.Security.Cryptography;

namespace PBrowser.Core.Services;

public static class PasswordGenerator
{
    private const string Uppercase = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lowercase = "abcdefghijkmnopqrstuvwxyz";
    private const string Digits = "23456789";
    private const string Symbols = "!@#$%^&*()-_=+[]{};:,.?";

    /// <summary>
    /// Generates a cryptographically random password. At least one character
    /// from each enabled class is included.
    /// </summary>
    public static string Generate(int length = 20, bool includeSymbols = true)
    {
        if (length < 8)
            throw new ArgumentOutOfRangeException(nameof(length), "Password length must be at least 8.");

        var sets = new List<string> { Uppercase, Lowercase, Digits };
        if (includeSymbols)
            sets.Add(Symbols);

        var all = string.Concat(sets);
        var chars = new char[length];
        var index = 0;

        foreach (var set in sets)
            chars[index++] = set[RandomNumberGenerator.GetInt32(set.Length)];

        while (index < length)
            chars[index++] = all[RandomNumberGenerator.GetInt32(all.Length)];

        // Fisher-Yates shuffle with a cryptographic RNG.
        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }
}
