namespace ManufacturingWorks.Web.Services;

public sealed class WorkspaceScope
{
    public Guid? LegalEntityId { get; private set; }

    public Guid? Resolve(IReadOnlyList<LegalEntity> entities)
    {
        if (LegalEntityId is { } current && entities.Any(entity => entity.Id == current))
        {
            return current;
        }

        return entities.FirstOrDefault(entity => entity.Status == "active")?.Id
            ?? entities.FirstOrDefault()?.Id;
    }

    public void Remember(Guid? legalEntityId) => LegalEntityId = legalEntityId;
}
