using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IStoreSupportTicketService
{
    Task<StoreSupportTicketResponse> CreateAsync(
        CreateStoreSupportTicketRequest request,
        Guid? userId,
        CancellationToken cancellationToken = default);

    Task<(List<StoreSupportTicketResponse> Tickets, int TotalCount)> ListAsync(
        string? status = null,
        int page = 1,
        int pageSize = 20);

    Task<StoreSupportTicketResponse?> GetByIdAsync(Guid id);

    Task<(bool Ok, StoreSupportTicketResponse? Ticket, string? Error)> UpdateAsync(
        Guid id,
        UpdateStoreSupportTicketRequest request);

    Task<int> CountOpenAsync();
}
