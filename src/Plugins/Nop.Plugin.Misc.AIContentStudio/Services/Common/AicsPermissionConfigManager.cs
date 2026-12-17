using Nop.Core.Domain.Customers;
using Nop.Services.Security;

namespace Nop.Plugin.Misc.AIContentStudio.Services.Common;

/// <summary>Role-based access: grant these in Configuration > Access control list. Administrators get all four by default.</summary>
public class AicsPermissionConfigManager : IPermissionConfigManager
{
    public IList<PermissionConfig> AllConfigs => new List<PermissionConfig>
    {
        new("Admin area. AI Content Studio. View", AiContentStudioDefaults.Permissions.VIEW, nameof(StandardPermission.ContentManagement), NopCustomerDefaults.AdministratorsRoleName),
        new("Admin area. AI Content Studio. Create and edit content", AiContentStudioDefaults.Permissions.MANAGE_CONTENT, nameof(StandardPermission.ContentManagement), NopCustomerDefaults.AdministratorsRoleName),
        new("Admin area. AI Content Studio. Approve and publish", AiContentStudioDefaults.Permissions.PUBLISH, nameof(StandardPermission.ContentManagement), NopCustomerDefaults.AdministratorsRoleName),
        new("Admin area. AI Content Studio. Settings, API keys and automation", AiContentStudioDefaults.Permissions.SETTINGS, nameof(StandardPermission.ContentManagement), NopCustomerDefaults.AdministratorsRoleName)
    };
}
