namespace YAT.Application.Features.Worksheets.DeleteWorksheet;

// Deletes one entire worksheet identified by its stable ProjectId and WorksheetId.
public sealed record DeleteWorksheetCommand(Guid ProjectId, Guid WorksheetId);
