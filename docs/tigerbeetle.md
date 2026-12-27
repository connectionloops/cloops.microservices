# TigerBeetle

Part of [Data Persistence](./data-persistence.md).

[TigerBeetle](https://docs.tigerbeetle.com/) is a database for accounts and transfers: balances, credits and debits, double-entry accounting. Use it when amounts must always add up. For everything else, use [SQL](./mssql.md).

The SDK registers the official .NET client, `TigerBeetle.Client`, checks it in `/readyz`, and adds helpers that turn your own keys into IDs. The rest of the API is TigerBeetle's own.

## Turn it on

```bash
export TB_ADDRESSES="127.0.0.1:3000"   # several replicas: 10.0.0.1:3000,10.0.0.2:3000,10.0.0.3:3000
export TB_CLUSTER_ID=0                 # the default
```

- Use **IP addresses**. The client rejects host names, including Kubernetes service names.
- The SDK ships the 0.18.2 client. **Upgrade the cluster to 0.18.2 or later before you deploy a service that uses it.**
- Without `TB_ADDRESSES`, no client is registered.

## Example

```csharp
using CLOOPS.microservices.Extensions;
using TigerBeetle;

namespace YourApp.Services;

public class LedgerService(Client client)
{
    private const uint Inr = 1;           // ledger: one per currency
    private const ushort Wallet = 100;    // account code: the kind of account
    private const ushort Payment = 200;   // transfer code: the reason

    public async Task OpenWalletAsync(Guid customerId)
    {
        var results = await client.CreateAccountsAsync(new[]
        {
            new Account
            {
                Id = client.GetAccountId(customerId),
                Ledger = Inr,
                Code = Wallet,
                Flags = AccountFlags.DebitsMustNotExceedCredits, // cannot go below zero
            },
        });

        foreach (var result in results)
            if (result.Status is not (CreateAccountStatus.Created or CreateAccountStatus.Exists))
                throw new InvalidOperationException($"Account was not created: {result.Status}");
    }

    /// <returns>False when the customer has too little money.</returns>
    public async Task<bool> PayAsync(string invoiceNumber, Guid customerId, Guid shopId, ulong paise)
    {
        var results = await client.CreateTransfersAsync(new[]
        {
            new Transfer
            {
                Id = client.GetTransactionId(invoiceNumber), // the same invoice can never be paid twice
                DebitAccountId = client.GetAccountId(customerId),
                CreditAccountId = client.GetAccountId(shopId),
                Amount = paise, // whole numbers only, in the smallest unit
                Ledger = Inr,
                Code = Payment,
            },
        });

        return results[0].Status switch
        {
            CreateTransferStatus.Created or CreateTransferStatus.Exists => true,
            CreateTransferStatus.ExceedsCredits => false,
            var status => throw new InvalidOperationException($"Payment {invoiceNumber} failed: {status}"),
        };
    }

    public async Task<UInt128> BalanceAsync(Guid customerId)
    {
        var accounts = await client.LookupAccountsAsync(new[] { client.GetAccountId(customerId) });
        return accounts.Length == 0 ? 0 : accounts[0].CreditsPosted - accounts[0].DebitsPosted;
    }
}
```

**A refused account or transfer does not throw.** Always check each result's status.

The client is a thread-safe singleton. Share it, and do not dispose it: the app does that at shutdown.

## IDs from your own keys

Every account and transfer has a 128-bit ID that you choose. These helpers always give the same ID for the same key, so you need no table that maps customers to accounts:

```csharp
using CLOOPS.microservices.Extensions;

UInt128 account = client.GetAccountId(customerId);              // a Guid
UInt128 savings = client.GetAccountId(customerId, subType: 2);  // a second account of the same customer
UInt128 shop = client.GetAccountId("shop-17");                  // a short string
UInt128 second = client.GetAccountId("shop-17", subType: 2);
UInt128 transfer = client.GetTransactionId(paymentId);          // a Guid
UInt128 invoice = client.GetTransactionId("inv-2026-0042");     // a short string
```

| Method | `Guid` | Other string |
| --- | --- | --- |
| `GetAccountId(id)`, `GetTransactionId(id)` | All 128 bits | At most 15 UTF-8 bytes |
| `GetAccountId(id, subType)` | First 112 bits, then `subType` | At most 13 UTF-8 bytes |

- A string that contains a `Guid` gives the same ID as the `Guid`. Other strings are case-sensitive.
- Nothing is hashed or cut off. A longer string throws an `ArgumentException`, and so do an empty string and an empty `Guid`.
- `subType` is 0 to 65,535, and anything else throws. It replaces the last 16 bits, so two `Guid`s that differ only there collide. Random `Guid`s are safe in practice.
- `GetAccountId(id)` and `GetAccountId(id, 0)` are different accounts.
- `GetAccountId(id)` and `GetTransactionId(id)` give the same number. That is fine: accounts and transfers have separate ID spaces.
- The layout is fixed, because these IDs stay in your ledger.
- Without a client, for example in a test, call the static form: `TigerBeetleClientExtensions.GetAccountId(customerId)`.

A [Snowflake ID](./snowflake-id.md) can be used directly: `(UInt128)orderId`. As text it is too long.

For an ID without a key, use `ID.Create()`. It is unique and sorts by time. Save it before you send the transfer, so that a retry can use the same one.

## Retries

Sending the same transfer twice is safe **if it has the same ID**. The second time the status is `Exists`, so treat that as success. A status such as `ExistsWithDifferentAmount` means the ID was used for something else: that is a bug, not a retry.

For NATS handlers this means: derive the ID from the message, and a redelivery does no harm.

## Reserving money

Send a transfer with `TransferFlags.Pending` to reserve an amount. Later, send a new transfer with its own ID and `PendingId` set to the first one: with `PostPendingTransfer` it is paid, with `VoidPendingTransfer` it is released. `Timeout`, in seconds, releases it automatically.

To make several transfers succeed or fail together, set `TransferFlags.Linked` on all but the last.

## Batching

One request can hold about 8,000 accounts or transfers, and is far faster than one request each. A request that is too large throws `TooMuchDataException`, so split long lists with `Chunk(8000)`.

The client also combines requests that are running at the same time, which is another reason to share it.

One refused item does not stop the others in the batch, unless they are linked. Results are in the order of the items you sent.

## Limits and failures

- **Calls have no timeout and take no `CancellationToken`.** While the cluster is down, a call waits until it is back. Use `WaitAsync(timeout, ct)` if the caller must not wait. The transfer may still happen afterwards, so retry with the same ID.
- Use the `...Async` methods. The others block a thread.
- Balances cannot be edited and transfers cannot be deleted. Correct a mistake with a transfer in the other direction.
- There is no transaction across TigerBeetle and SQL. Save your row first, then send the transfer with an ID derived from it, and repeat until it succeeds.

## Watching it

- **`/readyz`:** the check `tigerbeetle` looks up an account and answers `503` while the cluster [does not answer](./rest.md#readiness).
- **Log at startup:** `✅ Configured TigerBeetle client`, or `ℹ️ No TigerBeetle database configured`. The startup banner prints the addresses and the cluster ID.
- The SDK records no spans or metrics for TigerBeetle calls.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `InitializationException: Replica addresses format is invalid` | A host name in `TB_ADDRESSES`. Use IP addresses |
| Calls never return | The cluster is down, the port is wrong, or `TB_CLUSTER_ID` does not match the cluster |
| `ClientReleaseException` | The client and the cluster have incompatible versions. Upgrade the cluster |
| `ClientEvictedException` | Too many clients are connected, or this one was idle too long. Restart the pod, and create no clients of your own |
| `LedgerMustNotBeZero`, `CodeMustNotBeZero` | Set both on every account and transfer |
| `String IDs must fit in 15 UTF-8 bytes` | Use a `Guid` or a shorter key |

## Upstream documentation

- [.NET client](https://docs.tigerbeetle.com/coding/clients/dotnet/), with queries, linked events and all flags
- [Reference](https://docs.tigerbeetle.com/reference/) of accounts, transfers and every status

---

[Back to documentation index](./README.md)
