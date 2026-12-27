# Background processing

| You need to                                              | Use                                                          | If the pod dies                                   |
| -------------------------------------------------------- | ------------------------------------------------------------ | ------------------------------------------------- |
| Run something on a schedule                              | [Cron job](./background-jobs.md)                             | That run is lost; the next occurrence still runs  |
| Return now and finish a small piece of work in this pod  | [In-process queue](./background-work-queues.md)              | Waiting and running jobs are **lost**             |
| Finish the work even if this pod dies, or on another pod | [JetStream consumer](./consumer.md#_consumerid-optional)     | The message is redelivered                        |

Losing the job is the question that decides between the last two. If a lost job means a support ticket, use JetStream.
