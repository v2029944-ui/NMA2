namespace NexusMods.Networking.NexusWebApi.Auth;

internal interface IAccountStore
{
    bool CanPersist => OperatingSystem.IsWindows();
    AccountSecret? Read();
    void Save(AccountSecret account);
    void Forget();
}
