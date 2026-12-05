using His.Hope.Contracts.Manufacturing;

namespace His.Hope.ManufacturingService.Application.Ports;

/// <summary>Per-tenant identification settings: the GS1 company prefix and GLN, GTIN suggestions, and document numbers.</summary>
public interface IManufacturingCodeStore
{
    Gs1SettingsDto GetGs1Settings(string tenantKey);
    (Gs1SettingsDto? Settings, string? Error) UpdateGs1Settings(string tenantKey, UpdateGs1SettingsRequest request, string actor);
    (Gs1GtinSuggestionDto? Suggestion, string? Error) SuggestProductGtin(string tenantKey);
    Task<(DocumentNumberDto? Number, string? Error)> NextDocumentNumberAsync(string tenantKey, string documentType, CancellationToken cancellationToken);
}
