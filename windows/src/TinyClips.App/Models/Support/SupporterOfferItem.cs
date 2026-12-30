using System.Windows.Input;
using TinyClips.Core.Support;

namespace TinyClips.App.Models.Support;

/// <summary>One plan on the Support page: what it is called, what it costs, and how it is bought.</summary>
public sealed partial class SupporterOfferItem
{
    public SupporterOfferItem(SupporterOffer offer, ICommand purchaseCommand)
    {
        Plan = offer.Plan;
        PurchaseCommand = purchaseCommand;
        Title = TitleFor(offer.Plan);
        Description = offer.Plan switch
        {
            SupporterPlan.Monthly => AppText.Get("StoreMonthlyBilling"),
            SupporterPlan.Yearly => AppText.Get("StoreYearlyBilling"),
            _ => AppText.Get("StoreOneTimeBilling"),
        };
        Badge = offer.Plan switch
        {
            SupporterPlan.Yearly => AppText.Get("StoreAmazing"),
            SupporterPlan.OneTime => AppText.Get("StoreMostGenerousBadge"),
            _ => string.Empty,
        };
        PurchaseLabel = offer.Plan switch
        {
            SupporterPlan.Monthly => AppText.Format("StoreSubscribeMonthly", offer.FormattedPrice),
            SupporterPlan.Yearly => AppText.Format("StoreSubscribeYearly", offer.FormattedPrice),
            _ => AppText.Format("StoreBuy", offer.FormattedPrice),
        };
        PurchaseAutomationName = AppText.Format("StorePurchaseName", PurchaseLabel, Title);
    }

    public SupporterPlan Plan { get; }

    public ICommand PurchaseCommand { get; }

    public string Title { get; }

    public string Description { get; }

    public string Badge { get; }

    public bool HasBadge => Badge.Length > 0;

    public string PurchaseLabel { get; }

    public string PurchaseAutomationName { get; }

    public static string TitleFor(SupporterPlan plan) => plan switch
    {
        SupporterPlan.Monthly => AppText.Get("StoreMonthlyOffer"),
        SupporterPlan.Yearly => AppText.Get("StoreYearlyOffer"),
        _ => AppText.Get("StoreOneTimeOffer"),
    };
}
