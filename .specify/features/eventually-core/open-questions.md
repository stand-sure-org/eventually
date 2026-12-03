# Open questions

Decided Nov 25:

- **Name:** Eventually. Package StandSure.Eventually; repo stand-sure-org/stand-sure-eventually (you said yes; it needs creating on GitHub). No clash on nuget.org for StandSure.Eventually; an unrelated 2016 event-sourcing package owns the bare id Eventually.
- **Verb none:** a heartbeat, or a caller's request to reprocess without breaking time ordering.
- **Extension attributes:** entitytype, entityid, action and tenantid.
- **Subject:** {entitytype}:{action}:{entityid}, for prefix filtering by entity type, verb or one entity.
- **Type:** the constant standsure.eventually, with no reversed-domain prefix.
- **Topic order:** standsure.eventually.{entitytype}.{action}.{entityid}.{tenant}, noun then verb then id, since NATS and RabbitMQ both match left to right.
- **Verb casing:** lowercase everywhere.
- **Failed publish:** the caller decides; the library returns the failure, logs at Error and runs an optional handler.
- **Wire:** CloudEvents structured JSON.
- **Ids:** all strings; entity types may contain dots but not colons; the topic encodes.

Still open:

1. **Heartbeat vs reprocess:** should a none event say which it is, for example with a reason extension?
2. **Confirmation level:** for callers who roll back on failure, should the NATS adapter offer a server round trip or JetStream publish acknowledgement, and which is the default?
3. **Tenant:** unset tenantid on the wire with an explicit Tenant.None in code, and \_ in the topic (my pick), or a real sentinel value?
4. **Source:** one URI reference per service, for example urn:standsure:billing?
5. **Audit data:** new state, a diff, or before and after; the size cap; and whether audit gets a durable path despite no-ack.
6. **Functional version:** settled Dec 1: StandSure.Functional 1.0.0, with the public API analyzer and an approved API snapshot so later breaking changes are deliberate.
7. **Azure Service Bus adapter:** settled Dec 3: a code step in the adapter registers each subscriber's subscription together with its filter rule, and registering one that already exists succeeds (idempotent). The adapter creates both in one call, CreateSubscriptionAsync(CreateSubscriptionOptions, CreateRuleOptions), which installs that rule as the subscription's default rule. Creating the subscription first and adding the rule afterwards would leave the pass-through $Default rule in place, and because rules without actions are OR'd, the subscriber would receive every event on the topic. Azure's admin client is not idempotent (CreateSubscriptionAsync throws ServiceBusException with Reason MessagingEntityAlreadyExists), so the adapter calls create and treats that reason as success, rather than checking first and racing another instance. The subscription's name is a readable prefix of the subscriber's identity, cut to fit Service Bus's 50-character limit, followed by a hash of the full identity and the normalised filter together, so truncation can't make two subscribers collide. Registering again with the same filter finds the same subscription, and registering with a changed filter creates a new one instead of silently keeping the old rule; the old subscription then deletes itself through AutoDeleteOnIdle. The one fixed topic, standsure.eventually, is created idempotently at adapter setup in the same way (AlreadyExists is success), like the RabbitMQ exchange: one fixed entity, not per-topic provisioning, so FR-011 holds. Costs: the credential needs the Manage claim to create the topic and subscriptions, and each subscription sets AutoDeleteOnIdle (minimum 5 minutes) so abandoned ones clean themselves up. Whether instances share a subscription is the caller's choice, by the subscription name (open question 8); the subscriber's identity above is that name, or a generated unique one when none is given.
8. **Named subscriptions:** settled Dec 3: the caller chooses by the subscription name. Subscribers that use the same name and the same filter share one subscription, and each event goes to one of them (round-robin, as the backend balances it); a unique name gets its own copy of every event. SubscribeAsync is overloaded: SubscribeAsync(filter, name, handler, ct) takes the name, and SubscribeAsync(filter, handler, ct) keeps today's behaviour, a private subscription with a generated unique name that goes away when disposed. The doc comments on both say how the default is named. The group is the name and the filter together, so the same name with a different filter is a different group on every backend. Mapping: NATS core uses the name as the queue group; RabbitMQ declares a non-exclusive, non-durable, auto-delete queue named from the name plus a hash of the filter (the broker deletes it when its last consumer goes); Azure Service Bus uses it as open question 7 describes. A name that is empty, longer than 100 characters or holds anything but letters, digits, '-', '_' and '.' is a Validation failure, event.subscription_name.invalid. Redundancy patterns such as forwarding every event to a second queue belong in the backend's own configuration (Service Bus auto-forwarding, Event Grid), not in Eventually.

