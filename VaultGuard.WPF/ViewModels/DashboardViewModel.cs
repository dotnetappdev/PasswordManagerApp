using System.Collections.ObjectModel;
using Microsoft.Extensions.DependencyInjection;
using VaultGuard.Models;
using VaultGuard.Services.Interfaces;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace VaultGuard.WPF.ViewModels;

public class DashboardViewModel : BaseViewModel
{
    private readonly IPasswordItemService _passwordItemService;
    private readonly ICategoryInterface _categoryService;
    private readonly IAuthService _authService;
    private string _welcomeText = "Welcome!";
    private string _statusText = "Ready";
    private int _totalPasswordsCount;
    private int _favoritesCount;
    private int _categoriesCount;
    private PasswordItem? _selectedPasswordItem;
    private bool _isEditing;
    private bool _isCreating;
    private PasswordItem? _editItem;
    private string _selectedNavItem = "AllItems";
    private readonly IServiceProvider _serviceProvider;
    private string? _passwordWhenEditStarted;

    public DashboardViewModel(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
        _passwordItemService = serviceProvider.GetRequiredService<IPasswordItemService>();
        _categoryService = serviceProvider.GetRequiredService<ICategoryInterface>();
        _authService = serviceProvider.GetRequiredService<IAuthService>();
        
        RecentPasswordItems = new ObservableCollection<PasswordItem>();
        FavoritePasswordItems = new ObservableCollection<PasswordItem>();
        AllPasswordItems = new ObservableCollection<PasswordItem>();
        
        LoadDashboardDataAsync();
    }

    public string WelcomeText
    {
        get => _welcomeText;
        set => SetProperty(ref _welcomeText, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public int TotalPasswordsCount
    {
        get => _totalPasswordsCount;
        set => SetProperty(ref _totalPasswordsCount, value);
    }

    public int FavoritesCount
    {
        get => _favoritesCount;
        set => SetProperty(ref _favoritesCount, value);
    }

    public int CategoriesCount
    {
        get => _categoriesCount;
        set => SetProperty(ref _categoriesCount, value);
    }

    public ObservableCollection<PasswordItem> RecentPasswordItems { get; }
    public ObservableCollection<PasswordItem> FavoritePasswordItems { get; }
    public ObservableCollection<PasswordItem> AllPasswordItems { get; }

    public PasswordItem? SelectedPasswordItem
    {
        get => _selectedPasswordItem;
        set => SetProperty(ref _selectedPasswordItem, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (SetProperty(ref _isEditing, value))
            {
                OnPropertyChanged(nameof(IsInEditMode));
            }
        }
    }

    public bool IsCreating
    {
        get => _isCreating;
        set
        {
            if (SetProperty(ref _isCreating, value))
            {
                OnPropertyChanged(nameof(IsInEditMode));
            }
        }
    }

    public bool IsInEditMode => IsEditing || IsCreating;

    public PasswordItem? EditItem
    {
        get => _editItem;
        set => SetProperty(ref _editItem, value);
    }

    public string SelectedNavItem
    {
        get => _selectedNavItem;
        set
        {
            if (SetProperty(ref _selectedNavItem, value))
            {
                OnNavigationChanged();
            }
        }
    }

    private async Task LoadDashboardDataAsync()
    {
        try
        {
            IsLoading = true;
            StatusText = "Loading dashboard data...";

            // Load counts
            var allPasswordItems = await _passwordItemService.GetAllAsync();
            var activeItems = allPasswordItems.Where(i => !i.IsDeleted && !i.IsArchived).ToList();
            
            TotalPasswordsCount = activeItems.Count;
            FavoritesCount = activeItems.Count(i => i.IsFavorite);

            var categories = await _categoryService.GetAllAsync();
            CategoriesCount = categories.Count();

            // Load recent items (last 5)
            RecentPasswordItems.Clear();
            var recentItems = activeItems
                .OrderByDescending(i => i.CreatedAt)
                .Take(5);
            
            foreach (var item in recentItems)
            {
                RecentPasswordItems.Add(item);
            }

            // Load favorites
            FavoritePasswordItems.Clear();
            var favoriteItems = activeItems
                .Where(i => i.IsFavorite)
                .OrderByDescending(i => i.LastModified)
                .Take(10);

            foreach (var item in favoriteItems)
            {
                FavoritePasswordItems.Add(item);
            }

            // Load all items
            AllPasswordItems.Clear();
            foreach (var item in activeItems.OrderBy(i => i.Title))
            {
                AllPasswordItems.Add(item);
            }

            // Set default selection to first item if available
            if (AllPasswordItems.Any() && SelectedPasswordItem == null)
            {
                SelectedPasswordItem = AllPasswordItems.First();
            }

            // Set welcome message
            WelcomeText = $"Welcome! You have {TotalPasswordsCount} passwords secured.";
            StatusText = "Ready";
        }
        catch (Exception ex)
        {
            StatusText = $"Error loading dashboard: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task RefreshAsync()
    {
        await LoadDashboardDataAsync();
    }

    public enum SortOption
    {
        Title,
        Created,
        Modified,
        FrequentlyUsed,
        RecentlyUsed,
        NewestFirst,
        OldestFirst
    }

    public void ApplySort(SortOption option)
    {
        try
        {
            var list = AllPasswordItems.ToList();
            switch (option)
            {
                case SortOption.Title:
                    list = list.OrderBy(i => i.Title).ToList();
                    break;
                case SortOption.Created:
                    list = list.OrderBy(i => i.CreatedAt).ToList();
                    break;
                case SortOption.Modified:
                    list = list.OrderByDescending(i => i.LastModified).ToList();
                    break;
                case SortOption.FrequentlyUsed:
                    list = list.OrderByDescending(i => i.LastAccessedAt ?? DateTime.MinValue).ToList();
                    break;
                case SortOption.RecentlyUsed:
                    list = list.OrderByDescending(i => i.LastAccessedAt ?? DateTime.MinValue).ToList();
                    break;
                case SortOption.NewestFirst:
                    list = list.OrderByDescending(i => i.CreatedAt).ToList();
                    break;
                case SortOption.OldestFirst:
                    list = list.OrderBy(i => i.CreatedAt).ToList();
                    break;
            }

            AllPasswordItems.Clear();
            foreach (var item in list)
                AllPasswordItems.Add(item);
        }
        catch (Exception ex)
        {
            StatusText = $"Sort error: {ex.Message}";
        }
    }

    public async Task LogoutAsync()
    {
        try
        {
            await _authService.LogoutAsync();
            StatusText = "Logged out successfully";
        }
        catch (Exception ex)
        {
            StatusText = $"Logout error: {ex.Message}";
        }
    }

    private async void OnNavigationChanged()
    {
        // Clear selection when navigation changes
        SelectedPasswordItem = null;
        IsEditing = false;
        
        // Apply filter based on selected navigation
        await ApplyNavigationFilterAsync();
    }

    private async Task ApplyNavigationFilterAsync()
    {
        try
        {
            IsLoading = true;
            
            var allPasswordItems = await _passwordItemService.GetAllAsync();
            var activeItems = allPasswordItems.Where(i => !i.IsDeleted && !i.IsArchived);

            IEnumerable<PasswordItem> filteredItems = _selectedNavItem switch
            {
                "Favorites" => activeItems.Where(i => i.IsFavorite),
                "Categories" => activeItems.Where(i => i.Category != null),
                "AllItems" or _ => activeItems
            };

            // Update the collection
            AllPasswordItems.Clear();
            foreach (var item in filteredItems.ToList())
            {
                AllPasswordItems.Add(item);
            }

            StatusText = $"Showing {AllPasswordItems.Count} items";
        }
        catch (Exception ex)
        {
            StatusText = $"Filter error: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public void SelectPasswordItem(PasswordItem item)
    {
        SelectedPasswordItem = item;
        IsEditing = false;
    }

    public void StartEditing()
    {
        if (SelectedPasswordItem != null)
        {
            // Create a working copy for editing
            EditItem = CloneItem(SelectedPasswordItem);
            _passwordWhenEditStarted = EditItem.Password;
            IsCreating = false;
            IsEditing = true;
        }
    }

    public void StopEditing()
    {
        IsEditing = false;
        IsCreating = false;
        EditItem = null;
    }

    public async Task FilterPasswordItemsAsync(string searchText)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(searchText))
            {
                // If search is empty, reload all items
                await LoadDashboardDataAsync();
                return;
            }

            // Get all password items and filter them
            var allPasswordItems = await _passwordItemService.GetAllAsync();
            var activeItems = allPasswordItems.Where(i => !i.IsDeleted && !i.IsArchived);
            
            // Filter items based on search text (case-insensitive)
            var filteredItems = activeItems.Where(item =>
                (item.Title?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.Username?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.Website?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.PasskeyItem?.Notes?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.SecureNoteItem?.Content?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false)
            ).ToList();

            // Update the collection
            AllPasswordItems.Clear();
            foreach (var item in filteredItems)
            {
                AllPasswordItems.Add(item);
            }

            // Clear selection if current item is not in filtered results
            if (SelectedPasswordItem != null && !filteredItems.Contains(SelectedPasswordItem))
            {
                SelectedPasswordItem = null;
            }

            StatusText = $"Found {filteredItems.Count} matches";
        }
        catch (Exception ex)
        {
            StatusText = $"Search error: {ex.Message}";
        }
    }

    public void BeginCreate()
    {
        var newItem = new PasswordItem
        {
            Title = string.Empty,
            Type = ItemType.Login,
            IsFavorite = false,
            LastModified = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            LoginItem = new LoginItem()
        };

        // Set user ID from current authenticated user
        if (_authService.CurrentUser != null)
        {
            newItem.UserId = _authService.CurrentUser.Id;
        }

        EditItem = newItem;
        IsCreating = true;
        IsEditing = false;
        SelectedPasswordItem = null;
    }

    public void BeginEdit()
    {
        if (SelectedPasswordItem == null) return;
        EditItem = CloneItem(SelectedPasswordItem);
        _passwordWhenEditStarted = EditItem.Password;
        IsEditing = true;
        IsCreating = false;
    }

    public async Task SaveAsync()
    {
        if (EditItem == null) return;

        try
        {
            PasswordItem saved;
            if (IsCreating)
            {
                saved = await _passwordItemService.CreateAsync(EditItem);
            }
            else if (IsEditing)
            {
                // EditItem is a partial copy (no child row Ids, notes, custom fields, tags...). Saving it directly
                // inserted a second login row, lost the rest of the item, and clashed with the copy the app already
                // had loaded. Copy just the fields this form edits onto the real item and save that.
                var target = await _passwordItemService.GetByIdAsync(EditItem.Id);
                if (target == null)
                {
                    StatusText = "This item no longer exists";
                    return;
                }
                target.Title = EditItem.Title;
                target.Type = EditItem.Type;
                target.IsFavorite = EditItem.IsFavorite;
                target.Website = EditItem.Website;
                if (target.LoginItem != null || !string.IsNullOrEmpty(EditItem.Username))
                    target.Username = EditItem.Username;
                // Only when a new password was typed: the copy may not hold the (encrypted) current one.
                if (!string.IsNullOrEmpty(EditItem.Password) && EditItem.Password != _passwordWhenEditStarted)
                    target.Password = EditItem.Password;
                saved = await _passwordItemService.UpdateAsync(target);

                // The app shares one database context, so reloading would hand back this same object and the list
                // row wouldn't redraw; forget it so the reload builds a fresh one.
                try
                {
                    if (_serviceProvider.GetService<VaultGuard.DAL.VaultGuardDbContext>() is { } db)
                        VaultGuard.Services.Utilities.TrackedItems.Forget(db, saved.Id);
                }
                catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Couldn't reset the saved item before reloading", ex); }
            }
            else
            {
                return;
            }

            await RefreshAsync();
            // Select the saved item
            var match = AllPasswordItems.FirstOrDefault(i => i.Id == saved.Id);
            if (match != null)
            {
                SelectedPasswordItem = match;
            }

            var created = IsCreating; // StopEditing clears it
            StopEditing();
            StatusText = created ? "Item created" : "Item saved";
        }
        catch (Exception ex)
        {
            StatusText = $"Save error: {ex.Message}";
        }
    }

    public void CancelEdit()
    {
        StopEditing();
        StatusText = "Edit canceled";
    }

    private static PasswordItem CloneItem(PasswordItem source)
    {
        var clone = new PasswordItem
        {
            Id = source.Id,
            Title = source.Title,
            Description = source.Description,
            Type = source.Type,
            IsFavorite = source.IsFavorite,
            CreatedAt = source.CreatedAt,
            LastModified = source.LastModified,
            CategoryId = source.CategoryId,
            CollectionId = source.CollectionId,
            Website = source.Website,
            UserId = source.UserId // Preserve user ID when cloning
        };

        if (source.LoginItem != null)
        {
            clone.LoginItem = new LoginItem
            {
                Username = source.LoginItem.Username,
                Password = source.LoginItem.Password,
                WebsiteUrl = source.LoginItem.WebsiteUrl,
                UserId = source.LoginItem.UserId // Preserve user ID when cloning
            };
        }

        if (source.CreditCardItem != null)
        {
            clone.CreditCardItem = new CreditCardItem
            {
                CardholderName = source.CreditCardItem.CardholderName,
                CardNumber = source.CreditCardItem.CardNumber,
                ExpiryDate = source.CreditCardItem.ExpiryDate,
                CVV = source.CreditCardItem.CVV,
                UserId = source.CreditCardItem.UserId // Preserve user ID when cloning
            };
        }

        if (source.SecureNoteItem != null)
        {
            clone.SecureNoteItem = new SecureNoteItem
            {
                Title = source.SecureNoteItem.Title,
                Content = source.SecureNoteItem.Content,
                UserId = source.SecureNoteItem.UserId // Preserve user ID when cloning
            };
        }

        if (source.WiFiItem != null)
        {
            clone.WiFiItem = new WiFiItem
            {
                NetworkName = source.WiFiItem.NetworkName,
                Password = source.WiFiItem.Password,
                SecurityType = source.WiFiItem.SecurityType,
                UserId = source.WiFiItem.UserId // Preserve user ID when cloning
            };
        }

        if (source.PasskeyItem != null)
        {
            clone.PasskeyItem = new PasskeyItem
            {
                Website = source.PasskeyItem.Website,
                WebsiteUrl = source.PasskeyItem.WebsiteUrl,
                Username = source.PasskeyItem.Username,
                DisplayName = source.PasskeyItem.DisplayName,
                CredentialId = source.PasskeyItem.CredentialId,
                UserId = source.PasskeyItem.UserId // Preserve user ID when cloning
            };
        }

        // Other nested types can be cloned as needed in future

        return clone;
    }
}
