// The access a tool result or a stream event may ask the user to grant: the host's own sign-in routes, each under
// the host's own label. Whatever a result or an event names, only these become buttons.
const CONSENT_LABELS = {
  base: "Connect Azure",
  loganalytics: "Grant Log Analytics access",
  storage: "Grant Storage access",
  licenses: "Grant license reporting access",
  chargeback: "Grant cost allocation access",
  copilotcost: "Grant Copilot cost access",
  copilotchanges: "Grant Copilot cost changes",
  github: "Connect GitHub",
};

// GitHub is a sign-in of its own; every other key is a Microsoft Entra consent tier.
export function consentActionHref(key) {
  return key === "github" ? "/auth/github" : `/auth/microsoft?tier=${key}`;
}

// The key of one of the host's consent routes, or "" for any other address.
export function consentActionKey(href) {
  return (
    Object.keys(CONSENT_LABELS).find(
      (key) => consentActionHref(key) === href,
    ) || ""
  );
}

export function allowedConsentActions(actions) {
  const requested = new Set((actions || []).map((action) => action?.href));
  return Object.entries(CONSENT_LABELS)
    .filter(([key]) => requested.has(consentActionHref(key)))
    .map(([key, label]) => ({ label, href: consentActionHref(key) }));
}
