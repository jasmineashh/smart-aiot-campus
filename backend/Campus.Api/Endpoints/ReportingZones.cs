using Npgsql;
using NpgsqlTypes;

namespace Campus.Api.Endpoints;

internal static class ReportingZones
{
    private const string Eligible = "active AND code <> 'IRRIGATION-DEMO'";
    internal const string ListSql = $"SELECT code, name FROM irrigation.zones WHERE {Eligible} ORDER BY name";

    // INSERT ... SELECT writes one unlinked row for an omitted zone, zero rows for an invalid selection.
    internal const string SelectionSql = $"""
        SELECT id FROM irrigation.zones WHERE {Eligible} AND code = @zoneCode
        UNION ALL SELECT NULL::uuid WHERE @zoneCode IS NULL
        """;

    internal static void BindSelection(NpgsqlCommand command, string? code)
    {
        command.Parameters.Add("zoneCode", NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(code) ? DBNull.Value : code.Trim();
    }

    internal static IResult InvalidSelection() =>
        Results.BadRequest(new { message = "Choose an available irrigation zone or leave it blank." });
}
