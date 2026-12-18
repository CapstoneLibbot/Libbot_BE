using LiBot.Application.BookLending.Ports;
using LiBot.Application.BookLending.UseCases;
using LiBot.Application.Interfaces;
using LiBot.Application.Models;
using LiBot.Application.Models.Book;
using LiBot.Application.Models.BookItem;
using LiBot.Application.Models.Endpoint;
using LiBot.Application.Models.EndpointGroup;
using LiBot.Application.Models.EndpointGroupMember;
using LiBot.Application.Models.Floor;
using LiBot.Application.Models.Shelf;
using LiBot.Application.Models.Zone;
using LiBot.Application.Services;
using LiBot.Domain.Library;
using Microsoft.Extensions.DependencyInjection;
using BookCategoryResourceDto = LiBot.Application.Models.BookCategoryDto;
using BookItemResourceDto = LiBot.Application.Models.BookItemDto;
using EndpointGroupMemberResourceDto = LiBot.Application.Models.EndpointGroupMemberDto;
using EndpointGroupResourceDto = LiBot.Application.Models.EndpointGroupDto;
using ShelfResourceDto = LiBot.Application.Models.ShelfDto;
using ZoneResourceDto = LiBot.Application.Models.ZoneDto;
using LibraryEndpoint = LiBot.Domain.Library.Endpoint;

namespace LiBot.Api.Composition;

/// <summary>Registers application use cases at the executable composition root.</summary>
public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddLiBotApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IBookLendingService, BookLendingService>();
        services.AddScoped<IAisleService, AisleService>();
        services.AddScoped<IBookService, BookService>();
        services.AddScoped<IBookItemService, BookItemService>();
        services.AddScoped<IEndpointService, EndpointService>();
        services.AddScoped<IFloorService, FloorService>();
        services.AddScoped<IJobDataService, JobDataService>();
        services.AddScoped<IShelfService, ShelfService>();
        services.AddScoped<IZoneService, ZoneService>();
        services.AddScoped<IWorkflowDataService, WorkflowDataService>();
        services.AddScoped<IWorkflowManagementService, WorkflowManagementService>();
        services.AddScoped<IWorkflowDocumentService, WorkflowDocumentService>();
        services.AddScoped<IScheduleService, ScheduleService>();
        services.AddScoped<IRobotModelService, RobotModelService>();
        services.AddScoped<IRobotManagementService, RobotManagementService>();

        services.AddScoped<ILibraryResourceService<Aisle, AisleDto>, LibraryResourceService<Aisle, AisleDto>>();
        services.AddScoped<ILibraryResourceService<BookCategory, BookCategoryResourceDto>, LibraryResourceService<BookCategory, BookCategoryResourceDto>>();
        services.AddScoped<ILibraryResourceService<BookItem, BookItemResourceDto>, LibraryResourceService<BookItem, BookItemResourceDto>>();
        services.AddScoped<ILibraryResourceService<LibraryEndpoint, EndpointDto>, LibraryResourceService<LibraryEndpoint, EndpointDto>>();
        services.AddScoped<ILibraryResourceService<EndpointGroup, EndpointGroupResourceDto>, LibraryResourceService<EndpointGroup, EndpointGroupResourceDto>>();
        services.AddScoped<ILibraryResourceService<EndpointGroupMember, EndpointGroupMemberResourceDto>, LibraryResourceService<EndpointGroupMember, EndpointGroupMemberResourceDto>>();
        services.AddScoped<ILibraryResourceService<Shelf, ShelfResourceDto>, LibraryResourceService<Shelf, ShelfResourceDto>>();
        services.AddScoped<ILibraryResourceService<Zone, ZoneResourceDto>, LibraryResourceService<Zone, ZoneResourceDto>>();

        return services;
    }
}
