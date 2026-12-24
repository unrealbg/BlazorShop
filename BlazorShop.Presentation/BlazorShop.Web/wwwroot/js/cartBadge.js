import { getCookie } from './cookieStorage.js';

let handler = null;
let lastCart = null;

export function getCartCookie() {
  return getCookie('my-cart');
}

export function subscribeCartChanges(dotnet) {
  if (handler) return;
  lastCart = getCookie('my-cart');
  handler = setInterval(() => {
    const cur = getCookie('my-cart');
    if (cur !== lastCart) {
      lastCart = cur;
      try { dotnet.invokeMethodAsync('RefreshCartCount'); } catch {}
    }
  }, 800);
}

export function unsubscribeCartChanges() {
  if (handler) {
    clearInterval(handler);
    handler = null;
  }
}

export function closeDetails(detailsEl) {
  try {
    if (detailsEl && detailsEl.removeAttribute) {
      detailsEl.removeAttribute('open');
    }
  } catch {}
}
