import assert from "node:assert/strict";
import test from "node:test";

import {
  allowedConsentActions,
  consentActionHref,
  consentActionKey,
} from "../../src/frontend/src/lib/consentActions.js";

test("only the host's own consent routes become buttons, under the host's labels", () => {
  assert.deepEqual(
    allowedConsentActions([
      { label: "ignored", href: "/auth/microsoft?tier=loganalytics" },
      { label: "unsafe", href: "https://attacker.invalid/" },
      { label: "unsafe", href: "/auth/github?next=https://attacker.invalid/" },
      { label: "ignored", href: "/auth/github" },
      null,
    ]),
    [
      {
        label: "Grant Log Analytics access",
        href: "/auth/microsoft?tier=loganalytics",
      },
      { label: "Connect GitHub", href: "/auth/github" },
    ],
  );
  assert.deepEqual(allowedConsentActions(undefined), []);
});

test("GitHub is a sign-in of its own, not a Microsoft consent tier", () => {
  assert.equal(consentActionHref("github"), "/auth/github");
  assert.equal(consentActionHref("base"), "/auth/microsoft?tier=base");
  assert.equal(consentActionKey("/auth/github"), "github");
  assert.equal(consentActionKey("/auth/microsoft?tier=copilotcost"), "copilotcost");
  assert.equal(consentActionKey("/auth/microsoft?tier=github"), "");
  assert.equal(consentActionKey("https://attacker.invalid/auth/github"), "");
});
