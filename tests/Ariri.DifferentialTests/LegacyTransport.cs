using Ariri.Api.Legacy;

namespace Ariri.DifferentialTests;

/// <summary>Independent re-implementation of the legacy signature, used to build request payloads.</summary>
internal static class LegacyTransport
{
    public static string Md5(string input) => input.ToMd5();

    public static string DataSign(string table, string group, string id) =>
        Md5(table + group + id + ",TATAKOSAN");

    public static string TableSign(string table) => Md5(table + ",TATAKOSAN");

    public static string BooleanSign(bool value) => Md5(value ? "\"True\"" : "\"False\"");
}
