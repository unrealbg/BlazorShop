namespace BlazorShop.Web.Pages.Payments
{
    using System.Net;
    using System.Security.Claims;
    using System.Text.Json;

    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Web.Services;
    using BlazorShop.Web.Shared;
    using BlazorShop.Web.Shared.CookieStorage;
    using BlazorShop.Web.Shared.Models.Notifications;
    using BlazorShop.Web.Shared.Models.Payment;
    using BlazorShop.Web.Shared.Models.Product;
    using BlazorShop.Web.Shared.Services.Contracts;
    using Microsoft.AspNetCore.Components;

    public partial class Cart
    {
        private static readonly TimeSpan ProfilePrefillTimeout = TimeSpan.FromSeconds(5);

        private List<ProcessCart> _myCarts = [];
        private IReadOnlyList<CheckoutCartLine> _cartLines = [];
        private IEnumerable<GetProduct> _products = [];
        private IEnumerable<GetPaymentMethod> _paymentMethods = [];
        private bool _isCartLoading;
        private string? _cartLoadError;
        private string? _cartCookieWarning;
        private bool _hasTotalOverflow;
        private bool _isPaymentMethodsLoading;
        private string? _paymentMethodsError;
        private ShippingPolicy? _shippingPolicy;
        private bool _isShippingPolicyLoading;
        private string? _shippingPolicyError;
        private bool _isSavingCart;
        private string? _busyCartLineKey;
        private Guid? _processingMethodId = null;
        private bool _showPaymentDialog;
        private readonly ShippingAddressModel _shippingAddress = new();

        private bool _showBtDialog;
        private BankTransferInfo _btInfo = new();
        private CheckoutResult? _completedCheckout;

        [Inject]
        private ICheckoutAttemptStore CheckoutAttemptStore { get; set; } = default!;

        protected override async Task OnInitializedAsync()
        {
            await Task.WhenAll(PrefillShippingAddressAsync(), LoadCartAsync());
        }

        // Only a convenience: when the profile is slow or unavailable the customer types the address.
        private async Task PrefillShippingAddressAsync()
        {
            try
            {
                var profile = await this.AuthenticationService.GetProfile().WaitAsync(ProfilePrefillTimeout);
                if (profile is { Success: true, Data: not null })
                {
                    _shippingAddress.PrefillFrom(profile.Data);
                }
            }
            catch
            {
            }
        }

        private async Task LoadCartAsync()
        {
            _isCartLoading = true;
            _cartLoadError = null;
            _paymentMethodsError = null;
            _shippingPolicyError = null;
            _showPaymentDialog = false;

            var cartJson = await this.CookieStorageService.GetAsync(Constant.Cart.Name);
            var parsedCart = CartCookieParser.Parse(cartJson);
            _myCarts = parsedCart.Items.ToList();
            _cartCookieWarning = parsedCart.IsMalformed ? CartCookieParser.MalformedMessage
                : parsedCart.HasInvalidItems ? CartCookieParser.InvalidItemsMessage : null;

            if (!await this.LoadCartProductsAsync())
            {
                _cartLines = [];
                _paymentMethods = [];
                _isCartLoading = false;
                return;
            }

            this.BuildCartLines();
            await Task.WhenAll(LoadPaymentMethodsAsync(), LoadShippingPolicyAsync());
            _isCartLoading = false;
        }

        private async Task LoadPaymentMethodsAsync()
        {
            _isPaymentMethodsLoading = true;
            _paymentMethodsError = null;

            var paymentMethodsResult = await this.PaymentMethodService.GetPaymentMethods();
            if (this.QueryFailureNotifier.TryNotifyFailure(paymentMethodsResult, "Checkout", showToast: false))
            {
                _paymentMethods = [];
                _paymentMethodsError = FeedbackMessageResolver.ResolveQueryFailure(paymentMethodsResult, "We couldn't load payment methods right now. Please try again.");
                _isPaymentMethodsLoading = false;
                return;
            }

            _paymentMethods = paymentMethodsResult.Data ?? [];
            _isPaymentMethodsLoading = false;
        }

        // Checkout stays closed without the policy: the customer must see the total before ordering.
        private async Task LoadShippingPolicyAsync()
        {
            _isShippingPolicyLoading = true;
            _shippingPolicy = null;
            _shippingPolicyError = null;

            var result = await this.CartService.GetShippingPolicyAsync();
            if (this.QueryFailureNotifier.TryNotifyFailure(result, "Checkout", showToast: false) || result.Data is null)
            {
                _shippingPolicyError = FeedbackMessageResolver.ResolveQueryFailure(result, "We couldn't load the shipping cost right now. Please try again.");
            }
            else
            {
                _shippingPolicy = result.Data;
            }

            _isShippingPolicyLoading = false;
        }

        // The API accepts orders only from the customer role. This check just explains it before the attempt.
        private static bool IsAdminWithoutCustomerRole(ClaimsPrincipal user) =>
            user.IsInRole(Constant.Administration.AdminRole) && !user.IsInRole(Constant.Administration.CustomerRole);

        private bool HasUnavailableCartLines => _cartLines.Any(line => line.IsUnavailable);

        // Null when a line total cannot be represented.
        private decimal? CartSubtotal => _hasTotalOverflow ? null : _cartLines.Sum(line => line.LineTotal);

        // The same rule as the server. Null while the policy or the subtotal is unknown.
        private decimal? ShippingFee => CartSubtotal is { } subtotal ? _shippingPolicy?.CalculateFee(subtotal) : null;

        /// <summary>What is still missing for free shipping, zero once reached, null when the store has no such offer.</summary>
        private decimal? FreeShippingRemaining =>
            CartSubtotal is { } subtotal && _shippingPolicy is { StandardShippingFee: > 0m, FreeShippingThreshold: { } threshold }
                ? Math.Max(0m, threshold - subtotal)
                : null;

        private string CartSubtotalDisplay => CartSubtotal is { } subtotal ? Money(subtotal) : "Unavailable";

        private string CartGrandTotalDisplay => CartSubtotal is { } subtotal && ShippingFee is { } fee ? Money(subtotal + fee) : "Unavailable";

        private static string Money(decimal amount) => $"€ {amount:F2}";

        private void BuildCartLines()
        {
            _cartLines = CheckoutCartLineMapper.Build(_myCarts, _products);
            try
            {
                _ = _cartLines.Sum(line => line.LineTotal) + ShippingConstraints.StandardShippingFeeMax;
                _hasTotalOverflow = false;
            }
            catch (OverflowException)
            {
                _hasTotalOverflow = true;
            }
        }

        private async Task<bool> LoadCartProductsAsync()
        {
            var uniqueProductIds = _myCarts
                .Select(cart => cart.ProductId)
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();

            if (uniqueProductIds.Length == 0)
            {
                _products = [];
                return true;
            }

            var productTasks = uniqueProductIds.Select(id => this.ProductService.GetByIdAsync(id));
            var productResults = await Task.WhenAll(productTasks);
            var successfulProducts = new List<GetProduct>();

            foreach (var productResult in productResults)
            {
                if (productResult.Success && productResult.Data is not null)
                {
                    successfulProducts.Add(productResult.Data);
                    continue;
                }

                if (productResult.StatusCode == HttpStatusCode.NotFound)
                {
                    continue;
                }

                _products = [];
                _cartLoadError = FeedbackMessageResolver.ResolveQueryFailure(productResult, "We couldn't refresh your cart right now. Please try again.");
                return false;
            }

            _products = successfulProducts;
            return true;
        }

        private ProcessCart? GetCartItem(Guid productId, Guid? variantId)
        {
            return _myCarts.FirstOrDefault(x => x.ProductId == productId && x.VariantId == variantId);
        }

        private static string GetCartLineKey(Guid productId, Guid? variantId)
        {
            return $"{productId}:{variantId?.ToString() ?? "none"}";
        }

        private bool IsCartLineBusy(Guid productId, Guid? variantId)
        {
            return _busyCartLineKey == GetCartLineKey(productId, variantId) || _processingMethodId.HasValue || _isSavingCart;
        }

        private async Task HandleInputChange(ChangeEventArgs e, Guid productId, Guid? variantId)
        {
            var cartItem = GetCartItem(productId, variantId);
            if (cartItem is null || IsCartLineBusy(productId, variantId))
            {
                return;
            }

            try
            {
                var newQuantity = int.Parse(e.Value?.ToString() ?? "0");
                if (newQuantity == cartItem.Quantity)
                {
                    return;
                }

                _isSavingCart = true;
                _busyCartLineKey = GetCartLineKey(productId, variantId);

                if (newQuantity <= 0)
                {
                    _myCarts.RemoveAll(x => x.ProductId == productId && x.VariantId == variantId);
                    await this.SaveCart(_myCarts);
                    this.BuildCartLines();
                    this.NotificationService.NotifySuccess("Product removed from cart.", "Cart", NotificationKind.Order, addToInbox: false);
                    return;
                }

                cartItem.Quantity = newQuantity;
                await this.SaveCart(_myCarts);
                this.BuildCartLines();
                this.NotificationService.NotifySuccess("Cart quantity updated.", "Cart", NotificationKind.Order, addToInbox: false);
            }
            catch
            {
                this.NotificationService.NotifyError("Invalid quantity", "Cart", NotificationKind.Order, addToInbox: false);
            }
            finally
            {
                _isSavingCart = false;
                _busyCartLineKey = null;
                this.StateHasChanged();
            }
        }

        private async Task SaveCart(List<ProcessCart> myCarts)
        {
            _myCarts = myCarts;
            await this.CookieStorageService.SetAsync(Constant.Cart.Name, JsonSerializer.Serialize(_myCarts), 30);
        }

        private async Task RemoveCartItem(Guid productId, Guid? variantId)
        {
            if (IsCartLineBusy(productId, variantId))
            {
                return;
            }

            _isSavingCart = true;
            _busyCartLineKey = GetCartLineKey(productId, variantId);
            _myCarts.RemoveAll(x => x.ProductId == productId && x.VariantId == variantId);

            try
            {
                this.NotificationService.NotifySuccess("Product removed from cart.", "Cart", NotificationKind.Order, addToInbox: false);

                await this.CookieStorageService.RemoveAsync(Constant.Cart.Name);
                await this.SaveCart(_myCarts);
                this.BuildCartLines();
                this.StateHasChanged();
            }
            finally
            {
                _isSavingCart = false;
                _busyCartLineKey = null;
            }
        }

        private async Task SelectPaymentMethod(GetPaymentMethod paymentMethod)
        {
            if (paymentMethod is null || _processingMethodId.HasValue)
            {
                return;
            }

            if (HasUnavailableCartLines)
            {
                this.NotificationService.NotifyWarning(
                    "Remove unavailable items from the cart before checkout continues.",
                    "Checkout",
                    NotificationKind.Order,
                    addToInbox: false);
                return;
            }

            _processingMethodId = paymentMethod.Id;
            StateHasChanged();

            try
            {
                var checkout = new Checkout
                {
                    PaymentMethodId = paymentMethod.Id,
                    Carts = _myCarts
                        .Select(item => new CartLineRequest(item.ProductId, item.VariantId, item.Quantity))
                        .ToArray(),
                    ShippingAddress = _shippingAddress.ToDto(),
                };
                var result = await this.CartService.Checkout(checkout);

                if (result.Success && result.Payload is not null)
                {
                    await HandleSuccessfulCheckoutAsync(result.Payload, checkout);
                }
                else
                {
                    this.NotificationService.NotifyError(
                        result.Message ?? "Payment processing failed.",
                        "Checkout",
                        NotificationKind.Payment);
                }
            }
            catch
            {
                this.NotificationService.NotifyError("Payment processing failed.", "Checkout", NotificationKind.Payment);
            }
            finally
            {
                _processingMethodId = null;
                StateHasChanged();
            }
        }

        private async Task HandleSuccessfulCheckoutAsync(CheckoutResult result, Checkout checkout)
        {
            switch (result.PaymentKind)
            {
                case CheckoutPaymentKind.CashOnDelivery when result.Status == CheckoutStatus.Confirmed:
                    await ClearCartAfterCheckoutAsync(checkout);
                    this.NavigationManager.NavigateTo(BuildSuccessPath(result, "cod"), true);
                    return;
                case CheckoutPaymentKind.BankTransfer
                    when result.Status == CheckoutStatus.PendingPayment && result.BankTransfer is not null:
                    await ClearCartAfterCheckoutAsync(checkout);
                    _completedCheckout = result;
                    _btInfo = result.BankTransfer;
                    _showPaymentDialog = false;
                    _showBtDialog = true;
                    StateHasChanged();
                    return;
                case CheckoutPaymentKind.Stripe
                    when result.Status == CheckoutStatus.PendingPayment
                        && Uri.TryCreate(result.RedirectUrl, UriKind.Absolute, out var redirectUri):
                    await ClearCartAfterCheckoutAsync(checkout);
                    this.NavigationManager.NavigateTo(redirectUri.ToString(), true);
                    return;
                case CheckoutPaymentKind.Stripe when result.Status == CheckoutStatus.Confirmed:
                    await ClearCartAfterCheckoutAsync(checkout);
                    this.NavigationManager.NavigateTo(BuildSuccessPath(result, "stripe"), true);
                    return;
                default:
                    this.NotificationService.NotifyError(
                        "The server returned an incomplete checkout result. Your cart was not cleared.",
                        "Checkout",
                        NotificationKind.Payment);
                    return;
            }
        }

        private async Task ClearCartAfterCheckoutAsync(Checkout checkout)
        {
            var cartCleanupSucceeded = false;
            try
            {
                await this.CookieStorageService.RemoveAsync(Constant.Cart.Name);
                cartCleanupSucceeded = true;
            }
            catch
            {
                this.NotificationService.NotifyWarning(
                    "Your order was created, but this browser's cart could not be cleared automatically.",
                    "Cart cleanup",
                    NotificationKind.Order,
                    addToInbox: false);
            }

            _myCarts = [];
            this.BuildCartLines();
            _showPaymentDialog = false;

            if (!cartCleanupSucceeded)
            {
                return;
            }

            try
            {
                await this.CheckoutAttemptStore.ClearForIntentAsync(checkout);
            }
            catch
            {
                this.NotificationService.NotifyWarning(
                    "Your order was created and the cart was cleared, but this browser's checkout state could not be finalized.",
                    "Checkout cleanup",
                    NotificationKind.Order,
                    addToInbox: false);
            }
        }

        private static string BuildSuccessPath(CheckoutResult result, string paymentMethod)
        {
            return $"/payment-success?pm={paymentMethod}&order_id={result.OrderId:D}&reference={Uri.EscapeDataString(result.OrderReference)}";
        }

        private void ConfirmBankTransfer()
        {
            _showBtDialog = false;
            if (_completedCheckout is not null)
            {
                this.NavigationManager.NavigateTo(
                    BuildSuccessPath(_completedCheckout, "bank"),
                    true);
            }
        }

        private void Checkout()
        {
            this.NavigationManager.NavigateTo("/authentication/login/account");
        }

        private Task RetryLoadCartAsync()
        {
            return LoadCartAsync();
        }

        private Task RetryLoadPaymentMethodsAsync()
        {
            return LoadPaymentMethodsAsync();
        }

        private void Cancel()
        {
            _showPaymentDialog = false;
            _processingMethodId = null;
        }
    }
}
