using LiBot.Application.Models;
using LiBot.Application.Workflow;

namespace LiBot.Application.Services.Workflow;

public interface IWorkflowDocumentService
{
    IReadOnlyList<WorkflowTemplateResponse> GetTemplates();
    WorkflowTemplateResponse? GetTemplate(string templateId);
    string? ValidateSteps(IReadOnlyList<WorkflowStepWriteRequest> steps);
    string? ValidateTasks(IReadOnlyList<WorkflowTaskWriteRequest> tasks);
    string? ValidateTasksForWorkflowType(string workflowType, IReadOnlyList<WorkflowTaskWriteRequest> tasks);
    string? ValidateStructurePreserved(WorkflowAggregate existing, IReadOnlyList<WorkflowTaskWriteRequest> updatedTasks);
    Task<RobotWorkflowDocument?> BuildRobotDocumentAsync(Guid workflowId, string execution_mode, CancellationToken cancellationToken);
}
