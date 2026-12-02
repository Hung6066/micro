import {
  IDENTITY_ACCOUNT_SECURITY_PATH,
  identityAccountSecurityUrl,
} from "./identity-account-pages.util";

describe("identityAccountSecurityUrl", () => {
  it("points at the IdentityService account security page", () => {
    expect(identityAccountSecurityUrl("https://identity.example.test")).toBe(
      "https://identity.example.test/Account/Security",
    );
  });

  it("does not double the slash of an authority that ends with one", () => {
    expect(identityAccountSecurityUrl("https://identity.example.test/")).toBe(
      `https://identity.example.test${IDENTITY_ACCOUNT_SECURITY_PATH}`,
    );
  });

  it("uses the configured OIDC authority by default", () => {
    expect(identityAccountSecurityUrl()).toMatch(/\/Account\/Security$/);
  });
});
