using System.Security.Cryptography;
using System.Text;
using Ariri.Core.Admin;
using Newtonsoft.Json;

namespace Ariri.Api.Legacy;

/// <summary>
/// Byte-for-byte reproduction of Tatakosan's <c>ExtUtil.ToMD5</c>:
/// <c>MD5(UTF8(input + salt))</c>, lowercase 32 char hex, where the salt defaults to "no2don".
///
/// The salt is part of the legacy contract. It is configurable from the control plane, but its default
/// must stay "no2don" or every existing client signature becomes invalid.
/// </summary>
public static class LegacySign
{
    public const string DefaultSalt = LegacySamples.SignatureSalt;

    public static string ToMd5(this string? input, string salt = DefaultSalt)
    {
        // C# string concatenation maps null to the empty string, exactly like the original code.
        var bytes = Encoding.UTF8.GetBytes((input ?? string.Empty) + salt);
        var hash = MD5.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// The signature payload for Update/Delete/GetFullData/IsDataExist:
    /// <c>Table + Group + Id + "," + HashToken</c>. Table must already have had the legacy default
    /// applied (or not, depending on the endpoint's validation order).
    /// </summary>
    public static string DataSignPayload(string? table, string? group, string? id, string hashToken) =>
        (table ?? string.Empty) + (group ?? string.Empty) + (id ?? string.Empty) + "," + hashToken;

    /// <summary>The signature payload for CreateTable/IsTableExisted: <c>Table + "," + HashToken</c>.</summary>
    public static string TableSignPayload(string? table, string hashToken) =>
        (table ?? string.Empty) + "," + hashToken;

    /// <summary>
    /// Signature payload for the IsTableExisted content value. The original used
    /// <c>JsonConvert.SerializeObject(bool.ToString())</c>, which yields the quoted strings
    /// <c>"True"</c> / <c>"False"</c> — not JSON booleans.
    /// </summary>
    public static string BooleanContentPayload(bool value) =>
        JsonConvert.SerializeObject(value.ToString());

    /// <summary>
    /// Signature payload for a response object. Newtonsoft ordering/escaping is part of the contract;
    /// do not replace this with System.Text.Json.
    /// </summary>
    public static string SerializePayload(object? value) => JsonConvert.SerializeObject(value);

    /// <summary>
    /// Verifies a data signature (<c>Table+Group+Id+","+token</c>) and returns the salt that matched.
    ///
    /// Returning the matched salt matters: the legacy client verifies the *response* signature using the
    /// same material it used for the request. During a rotation overlap, a client still on the old salt
    /// must therefore receive a response signed with that old salt, otherwise the response check fails
    /// even though the request was accepted.
    /// </summary>
    public static bool TryVerifyDataSign(
        string? providedSign,
        string? table,
        string? group,
        string? id,
        ILegacySecretStore secrets,
        out string matchedSalt)
    {
        matchedSalt = string.Empty;
        if (providedSign is null)
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var (hashToken, salt) in secrets.Current.SignatureCandidates(now))
        {
            if (string.Equals(providedSign, DataSignPayload(table, group, id, hashToken).ToMd5(salt), StringComparison.Ordinal))
            {
                matchedSalt = salt;
                return true;
            }
        }

        return false;
    }

    /// <summary>Table-scoped variant for CreateTable / IsTableExisted (<c>Table+","+token</c>).</summary>
    public static bool TryVerifyTableSign(
        string? providedSign,
        string? table,
        ILegacySecretStore secrets,
        out string matchedSalt)
    {
        matchedSalt = string.Empty;
        if (providedSign is null)
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var (hashToken, salt) in secrets.Current.SignatureCandidates(now))
        {
            if (string.Equals(providedSign, TableSignPayload(table, hashToken).ToMd5(salt), StringComparison.Ordinal))
            {
                matchedSalt = salt;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Verifies the ClearPool token against the current value and, during overlap, the previous one.
    /// This is a direct string comparison, not a signature.
    /// </summary>
    public static bool VerifyClearToken(string? providedToken, ILegacySecretStore secrets)
    {
        if (providedToken is null)
        {
            return false;
        }

        var snapshot = secrets.Current;
        if (string.Equals(providedToken, snapshot.ClearToken, StringComparison.Ordinal))
        {
            return true;
        }

        return snapshot.OverlapActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
               && snapshot.PreviousClearToken is { } previous
               && string.Equals(providedToken, previous, StringComparison.Ordinal);
    }
}
