using ECommerce.DTOs;

namespace ECommerce.Services.Agent;

/// <summary>Request-scoped collector for tool side-channel cards returned to the UI.</summary>
public class AgentRunContext
{
    public Guid? UserId { get; set; }
    public List<AgentProductCardDto> Products { get; } = new();
    public List<AgentOrderCardDto> Orders { get; } = new();
    public List<AgentTicketCardDto> Tickets { get; } = new();
    public List<AgentLinkDto> Links { get; } = new();

    public void AddProduct(AgentProductCardDto card)
    {
        if (Products.Any(p => p.Id == card.Id)) return;
        if (Products.Count >= 6) return;
        Products.Add(card);
    }

    public void AddOrder(AgentOrderCardDto card)
    {
        if (Orders.Any(o => o.OrderCode == card.OrderCode)) return;
        if (Orders.Count >= 10) return;
        Orders.Add(card);
    }

    public void AddTicket(AgentTicketCardDto card)
    {
        if (Tickets.Any(t => t.Id == card.Id)) return;
        if (Tickets.Count >= 10) return;
        Tickets.Add(card);
    }

    public void EnsureLink(string label, string href)
    {
        if (Links.Any(l => l.Href == href)) return;
        Links.Add(new AgentLinkDto { Label = label, Href = href });
    }
}
