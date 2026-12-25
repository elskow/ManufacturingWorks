using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory;

public static class InventoryOwnershipDisplay
{
    public static bool IsConsignment(string? ownership) =>
        string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? ownership, bool canUseConsignment) =>
        canUseConsignment && IsConsignment(ownership)
            ? "consignment"
            : "owned";

    public static Guid? NormalizeOwnerPartyId(
        string? ownership,
        Guid? ownerPartyId,
        bool canUseConsignment,
        IReadOnlyList<BusinessPartner> consignmentPartners) =>
        Normalize(ownership, canUseConsignment) == "consignment"
            ? ownerPartyId ?? consignmentPartners.FirstOrDefault()?.Id
            : null;

    public static bool MatchesFilter(
        string? ownership,
        Guid? ownerPartyId,
        string ownershipFilter,
        Guid? ownerPartyFilterId)
    {
        if (!string.Equals(ownership, ownershipFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !IsConsignment(ownershipFilter)
            || ownerPartyFilterId is null
            || ownerPartyId == ownerPartyFilterId;
    }

    public static string QueryString(
        string? ownershipFilter,
        Guid? ownerPartyFilterId,
        bool canUseConsignment,
        IReadOnlyList<BusinessPartner> consignmentPartners)
    {
        var ownership = Normalize(ownershipFilter, canUseConsignment);
        var query = $"ownership={ownership}";

        if (ownership == "consignment"
            && NormalizeOwnerPartyId(ownership, ownerPartyFilterId, canUseConsignment, consignmentPartners) is { } owner)
        {
            query += $"&ownerPartyId={owner}";
        }

        return query;
    }

    public static string Label(
        string? ownership,
        Guid? ownerPartyId,
        IReadOnlyList<BusinessPartner> consignmentPartners)
    {
        if (!IsConsignment(ownership))
        {
            return UiText.T("Owned");
        }

        var partner = ownerPartyId is { } id
            ? consignmentPartners.FirstOrDefault(candidate => candidate.Id == id)
            : null;

        return partner is null
            ? UiText.T("Consignment · {0}", (ownerPartyId ?? Guid.Empty).ToString()[..8])
            : UiText.T("Consignment · {0} · {1}", partner.Code, partner.Name);
    }

    public static string CompactLabel(
        string? ownership,
        Guid? ownerPartyId,
        IReadOnlyList<BusinessPartner> consignmentPartners)
    {
        if (!IsConsignment(ownership))
        {
            return UiText.T("Owned");
        }

        var partner = ownerPartyId is { } id
            ? consignmentPartners.FirstOrDefault(candidate => candidate.Id == id)
            : null;

        return partner is null
            ? UiText.T("Consignment")
            : UiText.T("Consignment · {0}", partner.Code);
    }

    public static string BadgeClass(string? ownership) =>
        Display.BadgeToneClass(IsConsignment(ownership) ? "info" : "neutral");

    public static string OwnerOptionLabel(BusinessPartner partner) =>
        $"{partner.Code} · {partner.Name}";
}
