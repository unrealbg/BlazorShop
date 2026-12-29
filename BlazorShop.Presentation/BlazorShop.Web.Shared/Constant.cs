namespace BlazorShop.Web.Shared
{
    public static class Constant
    {
        public static class Product
        {
            public const string GetAll = "product/all";
            public const string GetCatalog = "product/catalog";
            public const string Get = "product/single";
            public const string Add = "product/add";
            public const string Update = "product/update";
            public const string Delete = "product/delete";
            public const string Variants = "product"; // base for product-specific variant routes
        }

        public static class ProductRecommendation
        {
            public const string Get = "productrecommendation";
        }

        public static class Category
        {
            public const string GetAll = "category/all";
            public const string GetAllForAdmin = "category/all/admin";
            public const string GetProductByCategory = "category/products-by-category";
            public const string Get = "category/single";
            public const string Add = "category/add";
            public const string Update = "category/update";
            public const string Delete = "category/delete";
        }

        public static class Seo
        {
            public const string Products = "admin/products";
            public const string Categories = "admin/categories";
            public const string Settings = "seo/settings";
            public const string AdminSettings = "admin/seo/settings";
            public const string Redirects = "admin/seo/redirects";
        }

        public static class Authentication
        {
            public const string Type = "Bearer";
            public const string Register = "authentication/create";
            public const string Login = "authentication/login";
            public const string ReviveToke = "authentication/refresh-token";
            public const string Logout = "authentication/logout";
            public const string ChangePassword = "authentication/change-password";
            public const string RequiredPasswordChange = "authentication/required-password-change";
            public const string ConfirmEmail = "authentication/confirm-email";
            public const string Profile = "authentication/profile";
            public const string UpdateProfile = "authentication/update-profile";
            public const string RequestEmailChange = "authentication/change-email/request";
            public const string ConfirmEmailChange = "authentication/change-email/confirm";
            public const string StartDemo = "demo/sessions";
            public const string EndDemo = "demo/session";
        }

        public static class ApiCallType
        {
            public const string Get = "get";
            public const string Post = "post";
            public const string Delete = "delete";
            public const string Update = "update";
        }

        public static class TokenStorage
        {
            public const string Key = "token";
        }

        public static class ApiClient
        {
            public const string PublicName = "Blazor-Client-Public";
            public const string PrivateName = "Blazor-Client-Private";
        }

        public static class Payment
        {
            public const string GetAll = "payment/methods";
        }

        public static class Cart
        {
            public const string Checkout = "cart/checkout";
            public const string Name = "my-cart";
            public const string GetUserOrders = "cart/user/orders";
            public const string ShippingPolicy = "cart/shipping-policy";
        }

        public static class Administration
        {
            public const string AdminRole = "Admin";
            public const string CustomerRole = "User";

            // Present only in the token of a temporary demo session; the API issues it under this name.
            public const string DemoSessionClaimType = "blazorshop_demo_session";
        }

        // Readable cookie that tells the storefront which account menu to draw. It holds only one of
        // these two values and is never proof of a session: any visitor can set it.
        public static class AuthUiHint
        {
            public const string Name = "blazorshop-auth-ui";
            public const string Customer = "user";
            public const string Admin = "admin";
        }

        public static class AdminUsers
        {
            public const string Base = "admin/users";
            public const string Roles = "admin/users/roles";
        }

        public static class AdminSettings
        {
            public const string Base = "admin/settings";
            public const string Store = "admin/settings/store";
            public const string Orders = "admin/settings/orders";
            public const string Shipping = "admin/settings/shipping";
            public const string Notifications = "admin/settings/notifications";
        }

        public static class AdminAudit
        {
            public const string Base = "admin/audit";
        }

        public static class AdminInventory
        {
            public const string Base = "admin/inventory";
            public const string Product = "admin/inventory/product";
            public const string Variant = "admin/inventory/variant";
        }

        public static class AdminOrders
        {
            public const string Base = "admin/orders";
            public const string CancelSuffix = "cancel";
        }

        public static class AdminPaymentEvents
        {
            public const string Base = "admin/payment-events";
            public const string Count = "admin/payment-events/count";
            public const string ResolveSuffix = "resolve";
        }

        public static class File
        {
            public const string Upload = "upload/image";

            // The same limit as FileUploadController.MaxFileSizeBytes in the API.
            public const long MaxUploadBytes = 5 * 1024 * 1024;
        }

        public static class Newsletter
        {
            public const string Subscribe = "newsletter/subscribe";
        }

        public static class Metrics
        {
            public const string Sales = "metrics/sales";
            public const string Traffic = "metrics/traffic";
        }
    }
}
