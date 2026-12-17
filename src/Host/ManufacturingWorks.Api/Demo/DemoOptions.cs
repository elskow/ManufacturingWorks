namespace ManufacturingWorks.Api.Demo;

public sealed class DemoOptions
{
    public bool Enabled { get; set; }

    public string TenantKey { get; set; } = "demo-workspace-v1";

    public string TenantName { get; set; } = "PT Nusantara Presisi";

    public string DemoEmail { get; set; } = "demo@manufacturingworks.local";

    public string DemoPassword { get; set; } = "Demo-Pass-12";

    public string ApproverEmail { get; set; } = "approver@manufacturingworks.local";

    public string ApproverPassword { get; set; } = "Demo-Pass-12";
}
