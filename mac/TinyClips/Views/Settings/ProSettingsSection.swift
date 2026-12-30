
#if APPSTORE
import SwiftUI

struct ProSettingsSection: View {
    @ObservedObject private var storeService = StoreService.shared

    var body: some View {
        if storeService.hasProTip {
            SettingsFormSection(L10n.text("StoreSupporter"), searchID: "StoreSupporter", icon: "star.fill") {
                LabeledContent {
                    Label(L10n.text("StoreSupporter"), systemImage: "star.fill")
                        .foregroundStyle(.orange)
                } label: {
                    Text(L10n.text("StoreThankYou"))
                    if let plan = storeService.activeProPlan {
                        Text(L10n.format("StoreActivePlan", plan.label))
                    }
                }

                SettingsActionRow(title: L10n.text("StoreSubscription"), searchID: "StoreSubscription") {
                    Button(L10n.text("StoreManageSubscription")) {
                        storeService.manageSubscriptions()
                    }

                    Button(L10n.text("StoreRestorePurchases")) {
                        Task { await storeService.restore() }
                    }
                    .disabled(storeService.isPurchasing)
                }
            }

        } else {
            ProSubscriptionView()
        }
    }
}
#endif
