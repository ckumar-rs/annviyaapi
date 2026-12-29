using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IOnboardingService
{
    Task<OnboardingProgressResponse> GetProgressAsync(Guid userId);
    Task<(bool Success, OnboardingProgressResponse? Progress, string? Error)> StartAsync(Guid userId, OnboardingStartRequest request);
    Task<(bool Success, OnboardingProgressResponse? Progress, string? Error)> UpdateBusinessAsync(Guid userId, OnboardingBusinessRequest request);
    Task<(bool Success, OnboardingProgressResponse? Progress, string? Error)> UpdateBrandingAsync(Guid userId, OnboardingBrandingRequest request);
    Task<(bool Success, OnboardingProgressResponse? Progress, string? Error)> PublishAsync(Guid userId);
    Task<IReadOnlyList<ThemeOptionResponse>> ListThemesAsync();
}

public interface IStoreDomainService
{
    Task<List<StoreDomainResponse>> ListAsync(Guid userId);
    Task<(bool Success, StoreDomainResponse? Domain, string? Error)> AddAsync(Guid userId, AddStoreDomainRequest request);
    Task<(bool Success, StoreDomainResponse? Domain, string? Error)> VerifyAsync(Guid userId, Guid domainId);
    Task<(bool Success, string? Error)> SetPrimaryAsync(Guid userId, Guid domainId);
    Task<(bool Success, StoreDomainResponse? Domain, string? Error)> MarkTlsReadyAsync(Guid userId, Guid domainId, bool isPlatformAdmin = false);
    Task<(bool Success, string? Error)> DeleteAsync(Guid userId, Guid domainId, bool isPlatformAdmin = false);
    Task<List<StoreDomainResponse>> ListAllForPlatformAsync();
    Task<(bool Success, StoreDomainResponse? Domain, string? Error)> RecheckForPlatformAsync(Guid actorUserId, Guid domainId);
    Task<int> ProcessPendingDnsAndTlsAsync(CancellationToken cancellationToken = default);
}

public interface IPlatformAdminService
{
    Task<List<PlatformTenantResponse>> ListTenantsAsync();
    Task<(bool Success, string? Error)> SetTenantStatusAsync(Guid tenantId, string status);
    Task<(bool Success, PlatformTenantResponse? Tenant, string? Error)> UpdateTenantAsync(
        Guid tenantId,
        UpdatePlatformTenantRequest request,
        Guid actorUserId);
    void AuditStatusChange(Guid actorUserId, Guid tenantId, string status);

    /// <summary>
    /// Create tenant + draft store, then invite the owner with an accept link (finishes via /onboarding).
    /// </summary>
    Task<(bool Success, PlatformProvisionTenantResponse? Result, string? Error)> ProvisionTenantWithOwnerInviteAsync(
        PlatformProvisionTenantRequest request,
        Guid actorUserId);

    Task<(bool Success, PlatformResendInviteResponse? Result, string? Error)> ResendOwnerInviteAsync(
        Guid tenantId,
        Guid actorUserId);

    Task<PlatformOpsInboxResponse> GetOpsInboxAsync();
    Task<(bool Success, string? Error)> DismissOpsItemAsync(
        PlatformOpsDismissRequest request,
        Guid actorUserId,
        bool ack);
    Task<PlatformHealthResponse> GetHealthAsync();
    Task<List<PlatformTenantTimelineEvent>> GetTenantTimelineAsync(Guid tenantId, int take = 50);
    Task<List<PlatformTenantNoteResponse>> ListTenantNotesAsync(Guid tenantId);
    Task<(bool Success, PlatformTenantNoteResponse? Note, string? Error)> AddTenantNoteAsync(
        Guid tenantId,
        string body,
        Guid actorUserId);
    Task<(bool Success, PlatformTenantNoteResponse? Note, string? Error)> UpdateTenantNoteAsync(
        Guid tenantId,
        Guid noteId,
        string body,
        Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteTenantNoteAsync(
        Guid tenantId,
        Guid noteId,
        Guid actorUserId);

    Task<PlatformOverviewResponse> GetOverviewAsync();
    Task<PlatformRevenueResponse> GetRevenueAsync();
    Task<List<PlatformSupportTicketResponse>> ListSupportTicketsAsync(Guid? tenantId = null, string? status = null);
    Task<(bool Success, PlatformSupportTicketResponse? Ticket, string? Error)> CreateSupportTicketAsync(
        CreatePlatformSupportTicketRequest request,
        Guid actorUserId);
    Task<(bool Success, PlatformSupportTicketResponse? Ticket, string? Error)> UpdateSupportTicketAsync(
        Guid ticketId,
        UpdatePlatformSupportTicketRequest request,
        Guid actorUserId);
    Task<(bool Success, string? Error)> DeleteSupportTicketAsync(Guid ticketId, Guid actorUserId);
}

public interface IStorefrontConfigService
{
    Task<StorefrontConfigResponse> GetResolvedConfigAsync();

    Task<(bool Ok, string? Error)> UpdateStoreNameAsync(string storeName);
}
