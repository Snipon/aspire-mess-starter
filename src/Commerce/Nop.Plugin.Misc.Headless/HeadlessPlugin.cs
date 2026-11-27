using Microsoft.AspNetCore.Http;
using Nop.Core.Domain.Orders;
using Nop.Core.Domain.Payments;
using Nop.Services.Common;
using Nop.Services.Configuration;
using Nop.Services.Payments;
using Nop.Services.Plugins;

namespace Nop.Plugin.Misc.Headless;

/// <summary>
/// The headless website's commerce backend: the JSON endpoints under /headless (see Controllers), and the payment
/// method of their checkout. The card is checked and decided by <see cref="Services.FakeCard"/> before the order is
/// placed; this method only records the payment as paid with the reference checkout passes in the order's custom
/// values. It is hidden from nopCommerce's own storefront checkout, and no card data reaches it.
/// </summary>
public class HeadlessPlugin(ISettingService settingService) : BasePlugin, IPaymentMethod, IMiscPlugin
{
    public Task<ProcessPaymentResult> ProcessPaymentAsync(ProcessPaymentRequest processPaymentRequest)
    {
        var result = new ProcessPaymentResult();
        if (processPaymentRequest.CustomValues.TryGetValue(HeadlessDefaults.PaymentReferenceValue, out var reference))
        {
            result.NewPaymentStatus = PaymentStatus.Paid;
            result.CaptureTransactionId = reference.Value;
        }
        else
        {
            result.AddError("This payment method is only available to the headless checkout.");
        }

        return Task.FromResult(result);
    }

    public Task PostProcessPaymentAsync(PostProcessPaymentRequest postProcessPaymentRequest) => Task.CompletedTask;

    public Task<bool> HidePaymentMethodAsync(IList<ShoppingCartItem> cart) => Task.FromResult(true);

    public Task<decimal> GetAdditionalHandlingFeeAsync(IList<ShoppingCartItem> cart) => Task.FromResult(decimal.Zero);

    public Task<CapturePaymentResult> CaptureAsync(CapturePaymentRequest capturePaymentRequest) =>
        Task.FromResult(new CapturePaymentResult { Errors = ["Capture method not supported"] });

    public Task<RefundPaymentResult> RefundAsync(RefundPaymentRequest refundPaymentRequest) =>
        Task.FromResult(new RefundPaymentResult { Errors = ["Refund method not supported"] });

    public Task<VoidPaymentResult> VoidAsync(VoidPaymentRequest voidPaymentRequest) =>
        Task.FromResult(new VoidPaymentResult { Errors = ["Void method not supported"] });

    public Task<ProcessPaymentResult> ProcessRecurringPaymentAsync(ProcessPaymentRequest processPaymentRequest) =>
        Task.FromResult(new ProcessPaymentResult { Errors = ["Recurring payment not supported"] });

    public Task<CancelRecurringPaymentResult> CancelRecurringPaymentAsync(CancelRecurringPaymentRequest cancelPaymentRequest) =>
        Task.FromResult(new CancelRecurringPaymentResult { Errors = ["Recurring payment not supported"] });

    public Task<bool> CanRePostProcessPaymentAsync(Order order) => Task.FromResult(false);

    public Task<IList<string>> ValidatePaymentFormAsync(IFormCollection form) => Task.FromResult<IList<string>>([]);

    public Task<ProcessPaymentRequest> GetPaymentInfoAsync(IFormCollection form) => Task.FromResult(new ProcessPaymentRequest());

    // Never shown: the method is hidden from the storefront checkout and skips the payment info step.
    public Type? GetPublicViewComponent() => null;

    public Task<string> GetPaymentMethodDescriptionAsync() => Task.FromResult("Fake card (headless checkout)");

    public bool SupportCapture => false;

    public bool SupportPartiallyRefund => false;

    public bool SupportRefund => false;

    public bool SupportVoid => false;

    public RecurringPaymentType RecurringPaymentType => RecurringPaymentType.NotSupported;

    public PaymentMethodType PaymentMethodType => PaymentMethodType.Standard;

    public bool SkipPaymentInfo => true;

    public override async Task InstallAsync()
    {
        await EnsureSettingsAsync();
        await base.InstallAsync();
    }

    public override async Task UpdateAsync(string currentVersion, string targetVersion)
    {
        await EnsureSettingsAsync();
        await base.UpdateAsync(currentVersion, targetVersion);
    }

    public override async Task UninstallAsync()
    {
        var payment = await settingService.LoadSettingAsync<PaymentSettings>();
        if (payment.ActivePaymentMethodSystemNames.Remove(HeadlessDefaults.SystemName))
        {
            await settingService.SaveSettingAsync(payment, settings => settings.ActivePaymentMethodSystemNames);
        }

        await base.UninstallAsync();
    }

    /// <summary>
    /// What the headless checkout needs beyond nopCommerce's defaults (idempotent): this payment method active, and
    /// guest checkout allowed (carts and the website's customers are guest customers). Products are created without
    /// shipping and tax exempt, so neither needs configuring.
    /// </summary>
    private async Task EnsureSettingsAsync()
    {
        var payment = await settingService.LoadSettingAsync<PaymentSettings>();
        if (!payment.ActivePaymentMethodSystemNames.Contains(HeadlessDefaults.SystemName))
        {
            payment.ActivePaymentMethodSystemNames.Add(HeadlessDefaults.SystemName);
            await settingService.SaveSettingAsync(payment, settings => settings.ActivePaymentMethodSystemNames);
        }

        var order = await settingService.LoadSettingAsync<OrderSettings>();
        if (!order.AnonymousCheckoutAllowed)
        {
            order.AnonymousCheckoutAllowed = true;
            await settingService.SaveSettingAsync(order, settings => settings.AnonymousCheckoutAllowed);
        }
    }
}
