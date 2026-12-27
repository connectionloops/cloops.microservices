# Feature Flags

Inject `IFeatureFlags` and ask. Flags come from [GrowthBook](https://www.growthbook.io), evaluated in memory.

```csharp
using CLOOPS.microservices;

namespace orders.Services;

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

| Call                                  | Returns                                                                     |
| ------------------------------------- | --------------------------------------------------------------------------- |
| `IsOn(key, attributes)`               | Whether the flag is on. An unknown flag is off                              |
| `Get(key, defaultValue, attributes)`  | The flag's value, or your default if it is unknown, null or cannot be converted |

`Get` converts when it can, so a flag of another type does not always give your default. Read as an `int`, `"25"` is 25, `true` is 1 and `25.7` is rounded to 26. Only a value like `"dark"` falls back. Keep the type in GrowthBook the same as in code.

Use `Get("my-flag", true)` for a flag that must stay on when GrowthBook has never answered.

## Turning it on

| Variable                | Default                           | Description                                                          |
| ----------------------- | --------------------------------- | -------------------------------------------------------------------- |
| `GROWTHBOOK_CLIENT_KEY` | None                              | SDK connection key. Setting it turns flags on                        |
| `GROWTHBOOK_API_HOST`   | `https://gb-proxy.ccnp.cloops.in` | GrowthBook proxy, not the GrowthBook web UI. Change it to use another |

The default is the public address, which works everywhere, including from a UI in the browser. A service inside the cluster should set `GROWTHBOOK_API_HOST` to the internal address of the proxy (`http://<service>.<namespace>`), so its requests stay in the cluster.

Create one SDK connection per language and project in GrowthBook (for example `orders-cs`) and scope it to that project. Leave payload encryption and "pass saved groups by reference" off: the SDK does not support either.

Without a client key you still get an `IFeatureFlags`. It returns your defaults, so app code needs no null checks.

## Attributes

Attributes say who is asking. GrowthBook uses them for targeting rules and percentage rollouts.

- Pass an object with only what your rules need: `new { id = userId, tenantId }`. Do not pass a whole entity.
- A plain value is the `id`: `flags.IsOn("new-checkout", userId)`.
- Names are camelCase and case-sensitive in GrowthBook. `TenantId` on a C# type is sent as `tenantId`.
- Percentage rollouts split on `id` unless the rule names another attribute. Without that attribute the caller is left out.

## When GrowthBook is down

Definitions reload in the background every 30 seconds, so a change reaches every pod within about that time. Nothing in a request waits on GrowthBook.

| Situation                     | Flags return                                                   |
| ----------------------------- | -------------------------------------------------------------- |
| Down at startup               | Your defaults, until the first successful reload               |
| Down later, or a bad response | The last known values                                          |
| A response with no flags      | The last known values                                          |
| First moments after startup   | Your defaults, because startup does not wait for the first load |

A response with no flags is treated as a mistake, because it would switch every flag to its default at once. The trade-off: if you delete a project's **last** flag, running pods keep its old value until they restart. Turn that flag off before you delete it.

The SDK logs one warning when reloading starts to fail and one line when it recovers.

## Advanced

When flags are on, `GrowthBookClient` from the official [`growthbook-c-sharp`](https://www.nuget.org/packages/growthbook-c-sharp) package is also in DI, for experiments and other features `IFeatureFlags` leaves out.
