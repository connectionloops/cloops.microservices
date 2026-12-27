# Background Processing

| You need to | Use | If the pod dies |
| --- | --- | --- |
| Run something on a schedule | [Cron job](./background-jobs.md) | That run is lost. The next one still happens |
| Run a loop as long as the app lives | [`BackgroundService`](./background-jobs.md#writing-the-loop-yourself) | It starts again with the pod |
| Return now and finish a small piece of work in this pod | [In-process queue](./background-work-queues.md) | Waiting and running jobs are **lost** |
| Finish the work even if this pod dies, or on another pod | [Durable consumer](./consumer.md) | The message is delivered again |

The last two differ in one question: what if the job is lost? If that means a support ticket, use a durable consumer.

If the job belongs to a database change, publish its message through the [outbox](./outbox.md). To refresh a cache, use its [`RefreshCron`](./caching.md) instead of a job.

---

[Back to documentation index](./README.md)
