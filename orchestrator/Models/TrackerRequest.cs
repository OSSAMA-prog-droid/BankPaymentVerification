namespace Orchestrator.Contracts;

public record Party(string BankId, string Account);

public record TrackRequest(
  string Channel,      // "IBFT" | "RAAST"
  decimal Amount,
  string Currency,     // "PKR"
  Party Sender,
  Party Beneficiary,
  string BankARef,
  string? SwitchRef,
  string? EndToEndId,
  DateTime? TxnTimestamp,
  string? Scenario
);

public record TrackResponse(string Tid, string Status, DateTime CreatedAt);
public record SendReply(bool ack, string switchRef);
public record BankBStatus(string switchRef, bool posted);
