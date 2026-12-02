# Traceability integration dependency

GitHub CI and Azure delivery use the same immutable FSCM-Traceability commit:
`b6ff0783288f94b360671917939c8942f0f4f025`.

This version contains the configuration-aware FscmGateway constructor and
ReceiptReconciliation on PalletOverview and FactoryDispatchPalletItem required
by the backend integration tests. Choosing the dependency by PR target branch
previously selected an older incompatible main version.

Update both pipeline references together and validate the backend against that
exact version. The test checkout does not deploy Traceability; release compatible
Traceability changes through its main pipeline before using the related new
receipt reconciliation and recall flows in production.
