namespace AvaSlefAccount.Models;

public class BaseModel
{
    public int Id { get; set; }
}

public class Account : BaseModel
{
    public string AccountCategory { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountKey { get; set; } = string.Empty;
    public string AccountValue { get; set; } = string.Empty;

    public override bool Equals(object? obj)
    {
        if (ReferenceEquals(this, obj))
        {
            return true;
        }

        return obj is Account other
            && Id == other.Id
            && string.Equals(AccountCategory, other.AccountCategory, StringComparison.Ordinal)
            && string.Equals(AccountName, other.AccountName, StringComparison.Ordinal)
            && string.Equals(AccountKey, other.AccountKey, StringComparison.Ordinal)
            && string.Equals(AccountValue, other.AccountValue, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Id, AccountCategory, AccountName, AccountKey, AccountValue);
    }
}
