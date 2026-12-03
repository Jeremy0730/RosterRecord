using CommunityToolkit.Mvvm.Input;
using RosterRecord.Models;

namespace RosterRecord.PageModels
{
    public interface IProjectTaskPageModel
    {
        IAsyncRelayCommand<ProjectTask> NavigateToTaskCommand { get; }
        bool IsBusy { get; }
    }
}