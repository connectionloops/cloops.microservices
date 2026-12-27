# Feature Flags

A feature flag lets you switch code on for some users, or change a value, without a deploy. Inject `IFeatureFlags` and ask. Flags come from [GrowthBook](https://www.growthbook.io) and are evaluated in memory, so a call is fast and never waits on the network.

```csharp
using CLOOPS.microservices;

namespace YourApp.Services;

public class CheckoutService(IFeatureFlags flags)
{
    public string Checkout(string userId, string tenantId)
    {
        var caller = new { id = userId, tenantId };
        var pageSize = flags.Get("page-size", 50, caller);

        return flags.IsOn("new-checkout", caller) ? $"new flow, {pageSize}" : $"old flow, {pageSize}";
    }
}
```

| Call | Returns |
| --- | --- |
| `IsOn(key, attributes)` | Whether the flag is on. An unknown flag is off |
| `Get(key, defaultValue, attributes)` | The flag's value, or your default if it is unknown, null or cannot be converted |

`attributes` is optional in both. For a flag that must stay on when GrowthBook has never answered, use `Get("my-flag", true)`.

`Get` converts when it can, so a flag of another type does not always give your default. Read as an `int`, `"25"` is 25, `true` is 1 and `25.7` is rounded to 26. Only a value like `"dark"` falls back. Keep the type in GrowthBook the same as in code.

## Turning it on

Set [`GROWTHBOOK_CLIENT_KEY`](./config.md#feature-flags) to the key of a GrowthBook SDK connection. Without it you still get an `IFeatureFlags`: `IsOn` returns `false` and `Get` returns your default, so your code needs no null checks.

`GROWTHBOOK_API_HOST` is the address of the GrowthBook proxy, not of its web UI. The default, `https://gb-proxy.ccnp.cloops.in`, is the public address of the Connection Loops proxy, which works everywhere, including from a UI in the browser. A service inside the cluster should set it to the internal address (`http://<service>.<namespace>`), so its requests stay in the cluster. If you use your own GrowthBook, set it to your own proxy.

In GrowthBook, create one SDK connection per language and project (for example `orders-cs`) and scope it to that project. Leave payload encryption and "pass saved groups by reference" off: the SDK does not support either.

## Attributes

Attributes say who is asking. GrowthBook uses them for targeting rules and percentage rollouts.

- Pass an object with only what your rules need: `new { id = userId, tenantId }`. A dictionary works too. Do not pass a whole entity.
- A plain value is the `id`: `flags.IsOn("new-checkout", userId)`.
- Names are camelCase and case-sensitive in GrowthBook. `TenantId` on a C# type is sent as `tenantId`.
- Percentage rollouts split on `id` unless the rule names another attribute. The same `id` always gets the same answer. Without that attribute the caller is left out.

## When GrowthBook is down

Definitions reload in the background every 30 seconds, so a change reaches every pod within about that time. A reload gives up after 10 seconds.

| Situation | Flags return |
| --- | --- |
| Down at startup | Your defaults, until the first successful reload |
| Down later, or a bad response | The last known values |
| A response with no flags | The last known values |
| First moments after startup | Your defaults, because startup does not wait for the first load |

A response with no flags is treated as a mistake, because it would switch every flag to its default at once. The trade-off: if you delete a project's **last** flag, running pods keep its old value until they restart. Turn that flag off before you delete it.

GrowthBook is not part of [`/readyz`](./rest.md#readiness): the service works without it.

## Observing flags

| Level | Log line |
| --- | --- |
| Information | `✅ Configured feature flags from GrowthBook at ...`, or `ℹ️ Feature flags return defaults (GROWTHBOOK_CLIENT_KEY not set)`, at startup |
| Information | `✅ Loaded feature flags from GrowthBook`, after the first load and when it recovers |
| Warning | `⚠️ GrowthBook refresh failed, using last known flags or defaults: ...`, once per outage |

There are no metrics or spans per flag. To see which way a request went, log it or add it to your own span.

## Testing

Write a small class that implements `IFeatureFlags`. See [Unit testing](./unit-testing.md#fakes-for-sdk-interfaces).

## More than flags

When flags are on, `GrowthBookClient` from the official [`growthbook-c-sharp`](https://www.nuget.org/packages/growthbook-c-sharp) package is also in DI, for experiments and other features `IFeatureFlags` leaves out. Without a client key it is not registered.

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| Every flag has its default | No client key, or no successful load yet | Look at the log lines above |
| `GrowthBook refresh failed` from the first start | Wrong key or address, an encrypted connection, or a project without flags | Open `<GROWTHBOOK_API_HOST>/api/features/<client key>`. It must return readable JSON with at least one flag |
| A rule never matches | An attribute is missing, or its name differs in letter case | Compare the names in GrowthBook with what you pass |
| A rollout includes nobody | The caller has no `id` | Pass one |

---

[Back to documentation index](./README.md)
