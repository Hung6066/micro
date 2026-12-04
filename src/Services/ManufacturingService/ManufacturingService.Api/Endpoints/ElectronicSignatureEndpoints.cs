/// <summary>Plan 2.1: lets the UI know which decisions need an electronic signature and how to supply it.</summary>
internal static class ElectronicSignatureEndpoints
{
    internal sealed record SignatureRequirementDto(string Method, string Route, string EntityType, string Action, IReadOnlyList<string> Meanings);

    internal sealed record SignaturePolicyDto(
        bool Enabled,
        int MaxAuthAgeMinutes,
        string ReasonHeader,
        string SignatureIdHeader,
        IReadOnlyList<SignatureRequirementDto> Requirements,
        bool RequireMfa);

    public static RouteGroupBuilder MapElectronicSignatureEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/signature-requirements", (IConfiguration configuration) =>
        {
            var requirements = ManufacturingSignatureRequirements.Table
                .Select(entry =>
                {
                    var separator = entry.Key.IndexOf(' ');
                    return new SignatureRequirementDto(entry.Key[..separator], entry.Key[(separator + 1)..],
                        entry.Value.EntityType, entry.Value.Action, entry.Value.Meanings);
                })
                .OrderBy(x => x.Route, StringComparer.Ordinal)
                .ToArray();
            return Results.Ok(new SignaturePolicyDto(
                configuration.GetValue("Manufacturing:Signatures:Enabled", true),
                Math.Clamp(configuration.GetValue("Manufacturing:Signatures:MaxAuthAgeMinutes", ManufacturingElectronicSignatureFilter.DefaultMaxAuthAgeMinutes), 1, 60),
                ManufacturingElectronicSignatureFilter.ReasonHeader,
                ManufacturingElectronicSignatureFilter.SignatureIdHeader,
                requirements,
                configuration.GetValue("Manufacturing:Signatures:RequireMfa", false)));
        });
        return api;
    }
}
