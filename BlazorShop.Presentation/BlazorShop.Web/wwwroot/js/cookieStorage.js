import { cartCookieDomain } from "./cartCookieConfig.js";

const cartCookieName = "my-cart";
// Cookies the storefront also reads: the cart and the account menu hint (no identity or credential).
const sharedCookieNames = [cartCookieName, "blazorshop-auth-ui"];
const cartLifetimeDays = 30;
const sharedCookieAttributes = `; SameSite=Lax${window.location.protocol === "https:" ? "; Secure" : ""}`;
const sharedDomain = resolveSharedDomain(cartCookieDomain);

adoptSharedCartCookie();

// These cookies are shared with the storefront only when this host belongs to the configured parent domain.
// Any other host (localhost, single-host setups) keeps host-only cookies.
function resolveSharedDomain(configuredDomain) {
  const domain = (configuredDomain ?? "").trim().replace(/^\./, "").toLowerCase();
  const host = window.location.hostname.toLowerCase();
  return domain && (host === domain || host.endsWith(`.${domain}`)) ? domain : "";
}

function readRawCartCookies() {
  const prefix = `${cartCookieName}=`;
  return document.cookie.split(";").map((cookie) => cookie.trim())
    .filter((cookie) => cookie.startsWith(prefix)).map((cookie) => cookie.substring(prefix.length));
}

function expireHostOnlyCookie(name) {
  document.cookie = `${name}=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/${sharedCookieAttributes}`;
}

// Host-only carts written before the shared domain was configured would shadow the shared cart.
// The shared cart wins; without one, the host-only cart becomes the shared cart.
function adoptSharedCartCookie() {
  const existing = readRawCartCookies();
  if (!sharedDomain || existing.length === 0) return;

  expireHostOnlyCookie(cartCookieName);
  if (readRawCartCookies().length === 0) {
    const expires = new Date(Date.now() + cartLifetimeDays * 24 * 60 * 60 * 1000).toUTCString();
    document.cookie = `${cartCookieName}=${existing[0]}; expires=${expires}; path=/; domain=${sharedDomain}${sharedCookieAttributes}`;
  }
}

// Returns the extra attributes for a shared cookie and clears its host-only copy.
// Other cookies are left unchanged.
function prepareSharedCookieAttributes(name) {
  if (!sharedCookieNames.includes(name)) return "";
  if (!sharedDomain) return sharedCookieAttributes;
  expireHostOnlyCookie(name);
  return `; domain=${sharedDomain}${sharedCookieAttributes}`;
}

export function setCookie(name, value, days = 0, path = "/") {
  if (!name || !value) {
    console.warn("Both name and value are required to set a cookie.");
    return;
  }

  let expires = "";
  if (days > 0) {
    const date = new Date();
    date.setTime(date.getTime() + days * 24 * 60 * 60 * 1000);
    expires = "; expires=" + date.toUTCString();
  }

  document.cookie = `${encodeURIComponent(name)}=${encodeURIComponent(value)}${expires}; path=${path}${prepareSharedCookieAttributes(name)}`;
}

export function getCookie(name) {
  if (!name) {
    console.warn("Cookie name is required to get a cookie.");
    return null;
  }

  const nameEQ = encodeURIComponent(name) + "=";
  const cookies = document.cookie.split(";");

  for (const cookie of cookies) {
    const trimmedCookie = cookie.trim();
    if (trimmedCookie.startsWith(nameEQ)) {
      const value = trimmedCookie.substring(nameEQ.length);
      try {
        return decodeURIComponent(value);
      } catch (error) {
        if (name === cartCookieName) return value;
        throw error;
      }
    }
  }

  return null;
}

export function removeCookie(name, path = "/") {
  if (!name) {
    console.warn("Cookie name is required to remove a cookie.");
    return;
  }

  document.cookie = `${encodeURIComponent(name)}=; Expires=Thu, 01 Jan 1970 00:00:00 GMT; path=${path}${prepareSharedCookieAttributes(name)}`;
}
