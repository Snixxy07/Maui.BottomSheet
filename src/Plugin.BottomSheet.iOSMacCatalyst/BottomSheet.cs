using AsyncAwaitBestPractices;
using System.Diagnostics.CodeAnalysis;

namespace Plugin.BottomSheet.iOSMacCatalyst;

/// <summary>
/// Represents a UI component that provides bottom sheet functionality, typically used to display additional contextual content or user actions on supported platforms.
/// </summary>
public sealed class BottomSheet : UINavigationController, IEnumerable<UIView>
{
    private const string AccessibilityIdentifier = "Plugin.BottomSheet.iOSMacCatalyst.BottomSheet";
    private const string PeekDetentId = "Plugin.Maui.BottomSheet.PeekDetentId";
    private const double IosBlurAnimationDuration = 0.35d;

    private readonly WeakEventManager _eventManager = new();
    private readonly UISheetPresentationControllerDetent _contentDetent;
    private readonly UISheetPresentationControllerDetent _peekDetent;
    private readonly UISheetPresentationControllerDetent _mediumDetent = UISheetPresentationControllerDetent.CreateMediumDetent();
    private readonly UISheetPresentationControllerDetent _largeDetent = UISheetPresentationControllerDetent.CreateLargeDetent();
    private readonly BottomSheetDelegate _bottomSheetDelegate = new();
    private readonly UIGestureRecognizer _dimViewGestureRecognizer;

    private double _peekHeight;
    private bool _isModal;

    private UIColor? _windowBackgroundColor;
    private UIColor? _backgroundColor;

    private BottomSheetContainerViewController? _containerViewController;
    private UIVisualEffectView? _iosBlurBackgroundView;
    private UIView? _iosLeafTouchBlockerView;
    private UIViewPropertyAnimator? _iosBlurAnimator;

    private BottomSheetSizeMode _sizeMode;
    private bool _isRestoringOldState;
    private ICollection<BottomSheetState> _states = [];
    private bool _addedLargeDetentSentinelForCustomDetent;
    private Task? _openTask;
    private Task? _closeTask;
    private bool _isOpening;
    private bool _isClosing;
    private bool _isDisposed;
    private bool _cancelRequestedDuringPresentation;

    /// <summary>
    /// Initializes a new instance of the <see cref="BottomSheet"/> class.
    /// Represents a bottom sheet component that provides a configurable and interactive user interface element.
    /// </summary>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Is validated.")]
    public BottomSheet()
    {
        SetToolbarHidden(true, false);
        SetNavigationBarHidden(true, false);

        _bottomSheetDelegate.StateChanged += BottomSheetDelegateOnStateChanged;
        _bottomSheetDelegate.ConfirmDismiss += BottomSheetDelegateOnConfirmDismiss;

        if (OperatingSystem.IsMacCatalyst()
            || (OperatingSystem.IsIOS()
                && OperatingSystem.IsIOSVersionAtLeast(16)))
        {
            _peekDetent = UISheetPresentationControllerDetent.Create(PeekDetentId, PeekHeightValue);
            _contentDetent = UISheetPresentationControllerDetent.Create(PeekDetentId, ContentHeightValue);
        }
        else
        {
            _peekDetent = UISheetPresentationControllerDetent.CreateMediumDetent();
            _contentDetent = UISheetPresentationControllerDetent.CreateMediumDetent();
        }

        _dimViewGestureRecognizer = new UITapGestureRecognizer(tap =>
        {
            if (tap.State == UIGestureRecognizerState.Ended
                && _isClosing == false
                && IsBeingDismissed == false
                && SheetPresentationController?.Delegate is not null)
            {
                if (_isOpening || IsBeingPresented || IsOpen == false)
                {
                    if (ModalInPresentation == false)
                    {
                        _cancelRequestedDuringPresentation = true;
                    }

                    return;
                }

                SheetPresentationController.Delegate.ShouldDismiss(SheetPresentationController);
                SheetPresentationController.Delegate.DidAttemptToDismiss(SheetPresentationController);
            }
        });
    }

    /// <summary>
    /// Triggered when the state of the object undergoes a change.
    /// </summary>
    public event EventHandler<BottomSheetStateChangedEventArgs> StateChanged
    {
        add => _eventManager.AddEventHandler(value);
        remove => _eventManager.RemoveEventHandler(value);
    }

    /// <summary>
    /// Indicates whether an operation or process has been canceled.
    /// </summary>
    public event EventHandler Canceled
    {
        add => _eventManager.AddEventHandler(value);
        remove => _eventManager.RemoveEventHandler(value);
    }

    /// <summary>
    /// Triggered when the frame content is updated or modified.
    /// </summary>
    public event EventHandler FrameChanged
    {
        add => _eventManager.AddEventHandler(value);
        remove => _eventManager.RemoveEventHandler(value);
    }

    /// <summary>
    /// Triggered when the layout of the user interface is modified.
    /// </summary>
    public event EventHandler LayoutChanged
    {
        add => _eventManager.AddEventHandler(value);
        remove => _eventManager.RemoveEventHandler(value);
    }

    /// <summary>
    /// Gets or sets the height at which the bottom sheet is partially expanded.
    /// </summary>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Is validated.")]
    public double PeekHeight
    {
        get => _peekHeight;
        set
        {
            _peekHeight = value;

            if ((OperatingSystem.IsMacCatalyst()
                || (OperatingSystem.IsIOS()
                    && OperatingSystem.IsIOSVersionAtLeast(16)))
                && SheetPresentationController?.Detents.Any(x => x.Identifier == PeekDetentId) == true)
            {
                SheetPresentationController?.InvalidateDetents();
            }
        }
    }

    /// <summary>
    /// Gets or sets the background color of the window.
    /// </summary>
    public UIColor? WindowBackgroundColor
    {
        get => _windowBackgroundColor;
        set
        {
            _windowBackgroundColor = value;
            ApplyWindowBackgroundColor();
        }
    }

    /// <summary>
    /// Gets or sets the background color of the component.
    /// </summary>
    public UIColor? BackgroundColor
    {
        get => _backgroundColor;
        set
        {
            _backgroundColor = value;
            ApplyBackgroundColor();
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the bottom sheet can be dragged.
    /// </summary>
    public bool Draggable
    {
        // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
        get => PresentationController?.PresentedView?.GestureRecognizers?[0] is not null
            && PresentationController.PresentedView.GestureRecognizers[0].Enabled;
        set
        {
            // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
            if (PresentationController?.PresentedView?.GestureRecognizers?[0] is not null)
            {
                PresentationController.PresentedView.GestureRecognizers[0].Enabled = value;
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the component is displayed as a modal dialog.
    /// </summary>
    [SuppressMessage("Minor Code Smell", "S6608:Prefer indexing instead of \"Enumerable\" methods on types implementing \"IList\"", Justification = "Improves readability and has no performance impact.")]
    public bool IsModal
    {
        get => _isModal;
        set
        {
            _isModal = value;

            RefreshDetents();
            _dimViewGestureRecognizer.Enabled = _isModal;
            UpdateLargestUndimmedDetentIdentifier();

            ApplyWindowBackgroundColor();
        }
    }

    /// <summary>
    /// Gets or sets the current state of the bottom sheet.
    /// </summary>
    public BottomSheetState State
    {
        get => SheetPresentationController?.SelectedDetentIdentifier.ToBottomSheetState() ?? BottomSheetState.Peek;
        set
        {
            if (ValidateState(value, State))
            {
                SheetPresentationController?.AnimateChanges(() =>
                {
                    SheetPresentationController.SelectedDetentIdentifier = value.ToPlatformState();

                    _bottomSheetDelegate.CurrentState = State;
                });
            }
        }
    }

    /// <summary>
    /// Gets or sets the collection of states associated with the application, process, or workflow.
    /// </summary>
    public ICollection<BottomSheetState> States
    {
        get
        {
            return _states;
        }

        set
        {
            _states = value;
            LogicalStates = value;
        }
    }

    /// <summary>
    /// Gets or sets the collection of states that define the possible configurations
    /// of the bottom sheet at different detent levels, such as Peek, Medium, and Large.
    /// </summary>
    public ICollection<BottomSheetState> LogicalStates
    {
        get
        {
            return SheetPresentationController is null ? [] : SheetPresentationController.Detents.ToBottomSheetStates();
        }

        set
        {
            SetDetents(value);
            UpdateLargestUndimmedDetentIdentifier();
        }
    }

    /// <summary>
    /// Gets a value indicating whether the bottom sheet is currently displayed.
    /// </summary>
    public bool IsOpen { get; private set; }

    /// <summary>
    /// Gets the visible rectangular region or boundary within which UI elements are displayed or interact.
    /// </summary>
    public Rect Frame
    {
        get
        {
            if (PresentationController is not UIPresentationController presentationController
                || presentationController.ContainerView is null
                || presentationController.PresentedView is not UIView presentedView)
            {
                return new(0, 0, 0, 0);
            }

            CGRect frame = presentationController.FrameOfPresentedViewInContainerView;
            frame.Y -= presentedView.LayoutMargins.Top;

            return new Rect(frame.X, frame.Y, frame.Width, frame.Height);
        }
    }

    /// <summary>
    /// Gets or sets the sizing behavior of the bottom sheet, determining whether it resizes
    /// to fit its content or adheres to predefined states.
    /// </summary>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Is validated.")]
    public BottomSheetSizeMode SizeMode
    {
        get => _sizeMode;
        set
        {
            _sizeMode = value;

            List<UISheetPresentationControllerDetent> detents = _sizeMode == BottomSheetSizeMode.FitToContent ? [_contentDetent] : SheetPresentationController?.Detents.ToList() ?? [_largeDetent];
            AddLargeDetentIfNecessary(detents);

            SheetPresentationController?.AnimateChanges(() =>
            {
                SheetPresentationController.Detents = detents.ToArray();
                SheetPresentationController.SelectedDetentIdentifier = UISheetPresentationControllerDetentIdentifier.Unknown;
                _bottomSheetDelegate.CurrentState = State;
            });

            UpdateLargestUndimmedDetentIdentifier();
        }
    }

    /// <summary>
    /// Gets or sets a custom calculation for determining the height of the BottomSheet
    /// when the SizeMode is set to FitToContent. Allows users to provide a function
    /// that calculates the desired content height based on specific requirements.
    /// </summary>
    public Func<double>? FitToContentCalculation { get; set; }

    /// <summary>
    /// Returns an enumerator that iterates through the collection of subviews.
    /// </summary>
    /// <returns>An enumerator for the collection of <see cref="UIView"/> objects.</returns>
    IEnumerator<UIView> IEnumerable<UIView>.GetEnumerator()
        => (IEnumerator<UIView>?)_containerViewController?.GetEnumerator() ?? Enumerable.Empty<UIView>().GetEnumerator();

    /// <summary>
    /// Called after the controller's view is loaded into memory.
    /// Configures the view by setting its accessibility identifier for better UI automation support.
    /// </summary>
    public override void ViewDidLoad()
    {
        base.ViewDidLoad();

        if (View is not null)
        {
            View.AccessibilityIdentifier = AccessibilityIdentifier;
        }
    }

    /// <summary>
    /// Invoked when the view is about to appear on the screen.
    /// </summary>
    /// <param name="animated">A boolean value indicating whether the appearance of the view should be animated.</param>
    public override void ViewWillAppear(bool animated)
    {
        base.ViewWillAppear(animated);

        UpdateLargestUndimmedDetentIdentifier();
        ApplyBackgroundColor();
        ApplyWindowBackgroundColor(this.GetTransitionCoordinator(), animated);

        if (UsesUndimmedBackdropOnIos())
        {
            // Non-fullscreen iOS sheets use an undimmed detent so the native dark scrim does not
            // stack under our custom blur overlay. Add a transparent touch blocker to keep modal behavior.
            EnsureIosLeafTouchBlockerView();
        }
        else
        {
            RemoveIosLeafTouchBlockerView();
        }

        if (GetBackdropView() is UIView view
            && view.GestureRecognizers is UIGestureRecognizer[] gestureRecognizers
            && gestureRecognizers.FirstOrDefault(gesture => gesture is UITapGestureRecognizer && ReferenceEquals(gesture, _dimViewGestureRecognizer) == false) is UITapGestureRecognizer defaultGestureRecognizer)
        {
            defaultGestureRecognizer.Enabled = false;
        }

        if (_iosLeafTouchBlockerView is UIView touchBlockerView)
        {
            AttachDimTapGestureRecognizer(touchBlockerView);
        }
        else if (GetBackdropView() is UIView backdropView)
        {
            AttachDimTapGestureRecognizer(backdropView);
        }
    }

    /// <summary>
    /// Called to notify that the view is about to disappear from the screen.
    /// </summary>
    /// <param name="animated">Indicates whether the disappearance of the view is being animated.</param>
    public override void ViewWillDisappear(bool animated)
    {
        base.ViewWillDisappear(animated);
        RemoveIosLeafTouchBlockerView();

        if (OperatingSystem.IsIOS()
            && !OperatingSystem.IsMacCatalyst())
        {
            AnimateIosBlurEffect(false, this.GetTransitionCoordinator(), animated);
            return;
        }

        WindowBackgroundColor = UIColor.Clear;
        ApplyWindowBackgroundColor();
    }

    /// <summary>
    /// Called after the view has disappeared from the screen.
    /// </summary>
    /// <param name="animated">Indicates whether the disappearance of the view was animated.</param>
    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);

        if (IsBeingDismissed || PresentingViewController is null)
        {
            StopAndDisposeIosBlurAnimator(finishCurrent: true);

            if (_iosBlurBackgroundView is not null)
            {
                _iosBlurBackgroundView.Effect = null;
            }
        }
    }

    /// <summary>
    /// Notifies the view controller that its view has just laid out its subviews.
    /// </summary>
    [SuppressMessage("Major Code Smell", "S1066:Mergeable \"if\" statements should be combined", Justification = "Improve readability.")]
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Is validated.")]
    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();

        if (_isDisposed)
        {
            return;
        }

        if (_sizeMode == BottomSheetSizeMode.FitToContent)
        {
            if (OperatingSystem.IsMacCatalyst()
                || (OperatingSystem.IsIOS()
                    && OperatingSystem.IsIOSVersionAtLeast(16)))
            {
                SheetPresentationController?.InvalidateDetents();
            }
        }

        _eventManager.RaiseEvent(
            this,
            EventArgs.Empty,
            nameof(LayoutChanged));

        _eventManager.RaiseEvent(
            this,
            EventArgs.Empty,
            nameof(FrameChanged));

        if (_iosBlurBackgroundView?.Superview is UIView dimmingView)
        {
            _iosBlurBackgroundView.Frame = dimmingView.Bounds;
        }

        if (_iosLeafTouchBlockerView?.Superview is UIView containerView)
        {
            _iosLeafTouchBlockerView.Frame = containerView.Bounds;
        }
    }

    /// <summary>
    /// Sets the content view for the activity to the specified layout resource.
    /// </summary>
    /// <param name="view">The view to be used as the content of the bottom sheet.</param>
    public void SetContentView(UIView view)
    {
        _containerViewController = new BottomSheetContainerViewController(view);

        SetViewControllers([_containerViewController], false);
    }

    /// <summary>
    /// Asynchronously opens the bottom sheet on the specified window.
    /// </summary>
    /// <param name="window">The window to which the bottom sheet is attached.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Awaits in-flight presentation task on the UI thread.")]
    public async Task OpenAsync(UIWindow? window)
    {
        if (_openTask is not null)
        {
            await _openTask.ConfigureAwait(true);
            return;
        }

        if (IsOpen || _isDisposed)
        {
            return;
        }

        _isOpening = true;
        _cancelRequestedDuringPresentation = false;

        Task openTask = OpenCoreAsync(window);
        _openTask = openTask;

        try
        {
            await openTask.ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_openTask, openTask))
            {
                _openTask = null;
            }

            _isOpening = false;
        }
    }

    /// <summary>
    /// Closes the bottom sheet asynchronously.
    /// </summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Awaits in-flight dismissal task on the UI thread.")]
    public async Task CloseAsync()
    {
        if (_closeTask is not null)
        {
            await _closeTask.ConfigureAwait(true);
            return;
        }

        _isClosing = true;
        Task closeTask = CloseCoreAsync();
        _closeTask = closeTask;

        try
        {
            await closeTask.ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_closeTask, closeTask))
            {
                _closeTask = null;
            }

            _isClosing = false;
        }
    }

    /// <summary>
    /// Cancels the bottom sheet.
    /// </summary>
    public void Cancel()
    {
        if (_isClosing || IsBeingDismissed)
        {
            return;
        }

        if (_isOpening || IsBeingPresented || IsOpen == false)
        {
            _cancelRequestedDuringPresentation = true;
            return;
        }

        _eventManager.RaiseEvent(this, EventArgs.Empty, nameof(Canceled));
    }

    /// <summary>
    /// Consumes a pending cancel request recorded while presentation was in progress.
    /// </summary>
    /// <returns><c>true</c> if a cancel request was pending and can still be processed; otherwise, <c>false</c>.</returns>
    internal bool TryConsumePendingCancelRequest()
    {
        if (_cancelRequestedDuringPresentation == false)
        {
            return false;
        }

        _cancelRequestedDuringPresentation = false;
        return ModalInPresentation == false
            && _isClosing == false
            && IsBeingDismissed == false;
    }

    /// <summary>
    /// Releases the resources used by the current instance of the class.
    /// </summary>
    /// <param name="disposing">Indicates whether the method call comes from a Dispose method (its value is true) or from a finalizer (its value is false).</param>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing)
        {
            return;
        }

        _isDisposed = true;
        _cancelRequestedDuringPresentation = false;

        _peekDetent.Dispose();
        _mediumDetent.Dispose();
        _largeDetent.Dispose();
        _contentDetent.Dispose();

        _bottomSheetDelegate.StateChanged -= BottomSheetDelegateOnStateChanged;
        _bottomSheetDelegate.ConfirmDismiss -= BottomSheetDelegateOnConfirmDismiss;
        _bottomSheetDelegate.Dispose();

        RemoveIosLeafTouchBlockerView();
        _iosLeafTouchBlockerView?.Dispose();
        _iosLeafTouchBlockerView = null;
        _dimViewGestureRecognizer.Dispose();
        StopAndDisposeIosBlurAnimator(finishCurrent: true);
        _iosBlurBackgroundView?.RemoveFromSuperview();
        _iosBlurBackgroundView?.Dispose();
        _iosBlurBackgroundView = null;

        if (IsOpen)
        {
            _containerViewController?.Dispose();
        }
    }

    private async Task OpenCoreAsync(UIWindow? window)
    {
        InitSheetPresentationController();

        if (window?.CurrentViewController() is UIViewController parent
            && ReferenceEquals(parent, this) == false)
        {
            await parent.PresentViewControllerAsync(this, true).ConfigureAwait(true);
        }

        IsOpen = ReferenceEquals(View?.Window?.CurrentViewController(), this);
    }

    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "Awaits in-flight presentation task before dismissing on the UI thread.")]
    private async Task CloseCoreAsync()
    {
        _cancelRequestedDuringPresentation = false;

        if (_openTask is not null)
        {
            await _openTask.ConfigureAwait(true);
        }

        if (PresentingViewController is not null
            && IsBeingDismissed == false)
        {
            await DismissViewControllerAsync(true).ConfigureAwait(true);
        }

        if (ViewControllers?.FirstOrDefault(x => x is BottomSheetContainerViewController) is BottomSheetContainerViewController
            container)
        {
            container.RemoveFromParentViewController();
            container.Dispose();
        }

        IsOpen = false;
    }

    /// <summary>
    /// Initializes the sheet presentation controller by setting its delegate and
    /// configuring preferred edge attachment behavior for compact height.
    /// </summary>
    private void InitSheetPresentationController()
    {
        if (SheetPresentationController is null)
        {
            return;
        }

        if (!ReferenceEquals(SheetPresentationController.Delegate, _bottomSheetDelegate))
        {
            SheetPresentationController.Delegate = _bottomSheetDelegate;
        }

        SheetPresentationController.PrefersEdgeAttachedInCompactHeight = true;
    }

    private void SetLargestUndimmedDetentIdentifier(
        UISheetPresentationController sheetPresentationController,
        string detentIdentifier)
    {
        // .NET binding exposes LargestUndimmedDetentIdentifier as enum (Unknown/Medium/Large),
        // so custom detent identifiers are applied through KVC to preserve leaf undim behavior.
        using NSString largestUndimmedDetentIdentifier = new(detentIdentifier);
        using NSString largestUndimmedDetentIdentifierKey = new("largestUndimmedDetentIdentifier");
        sheetPresentationController.SetValueForKey(largestUndimmedDetentIdentifier, largestUndimmedDetentIdentifierKey);
    }

    /// <summary>
    /// Applies the specified color as the background color for the application window.
    /// </summary>
    private void ApplyWindowBackgroundColor(IUIViewControllerTransitionCoordinator? coordinator = null, bool animated = true)
    {
        // On iOS, use a custom blur overlay instead of the default dimming color.
        if (OperatingSystem.IsIOS()
            && !OperatingSystem.IsMacCatalyst())
        {
            if (GetBackdropView() is UIView dimmingView)
            {
                dimmingView.BackgroundColor = UIColor.Clear;
                EnsureIosBlurBackgroundView(dimmingView);
                AnimateIosBlurEffect(IsModal, coordinator, animated: animated);
            }

            return;
        }

        // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
        if (PresentationController?.ContainerView?.Subviews.Length > 0)
        {
            UIView.Animate(0.25, () => PresentationController.ContainerView.Subviews[0].BackgroundColor = IsModal ? WindowBackgroundColor : UIColor.Clear);
        }
    }

    private void EnsureIosBlurBackgroundView(UIView dimmingView)
    {
        if (_iosBlurBackgroundView is null)
        {
            _iosBlurBackgroundView = new UIVisualEffectView
            {
                UserInteractionEnabled = false,
                Effect = null,
            };
        }

        if (!ReferenceEquals(_iosBlurBackgroundView.Superview, dimmingView))
        {
            _iosBlurBackgroundView.RemoveFromSuperview();
            dimmingView.AddSubview(_iosBlurBackgroundView);
        }

        dimmingView.BringSubviewToFront(_iosBlurBackgroundView);
        _iosBlurBackgroundView.Frame = dimmingView.Bounds;
    }

    private void EnsureIosLeafTouchBlockerView()
    {
        if (PresentationController?.ContainerView is not UIView containerView
            || PresentationController.PresentedView is not UIView presentedView)
        {
            return;
        }

        if (_iosLeafTouchBlockerView is null)
        {
            // Invisible hit-test layer between presented sheet and underlying page.
            _iosLeafTouchBlockerView = new UIView
            {
                BackgroundColor = UIColor.Clear,
                UserInteractionEnabled = true,
                AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
            };
        }

        if (!ReferenceEquals(_iosLeafTouchBlockerView.Superview, containerView))
        {
            _iosLeafTouchBlockerView.RemoveFromSuperview();
            containerView.InsertSubviewBelow(_iosLeafTouchBlockerView, presentedView);
        }
        else
        {
            containerView.InsertSubviewBelow(_iosLeafTouchBlockerView, presentedView);
        }

        _iosLeafTouchBlockerView.Frame = containerView.Bounds;
    }

    private void RemoveIosLeafTouchBlockerView()
    {
        if (_iosLeafTouchBlockerView is null)
        {
            return;
        }

        if (ReferenceEquals(_dimViewGestureRecognizer.View, _iosLeafTouchBlockerView))
        {
            _iosLeafTouchBlockerView.RemoveGestureRecognizer(_dimViewGestureRecognizer);
        }

        _iosLeafTouchBlockerView.RemoveFromSuperview();
    }

    private void AttachDimTapGestureRecognizer(UIView targetView)
    {
        if (ReferenceEquals(_dimViewGestureRecognizer.View, targetView))
        {
            return;
        }

        _dimViewGestureRecognizer.View?.RemoveGestureRecognizer(_dimViewGestureRecognizer);
        targetView.AddGestureRecognizer(_dimViewGestureRecognizer);
    }

    private void AnimateIosBlurEffect(bool isVisible, IUIViewControllerTransitionCoordinator? coordinator = null, bool animated = true)
    {
        if (_iosBlurBackgroundView is null)
        {
            return;
        }

        StopAndDisposeIosBlurAnimator(finishCurrent: true);

        UIVisualEffect? targetEffect = isVisible
            ? UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemUltraThinMaterialDark)
            : null;

        if (animated == false)
        {
            _iosBlurBackgroundView.Effect = targetEffect;
            return;
        }

        if (coordinator is not null)
        {
            UIVisualEffect? cancelledEffect = isVisible
                ? null
                : UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemUltraThinMaterialDark);

            bool queued = coordinator.AnimateAlongsideTransition(
                _ =>
                {
                    if (_iosBlurBackgroundView is not null)
                    {
                        _iosBlurBackgroundView.Effect = targetEffect;
                    }
                },
                context =>
                {
                    if (_iosBlurBackgroundView is null)
                    {
                        return;
                    }

                    _iosBlurBackgroundView.Effect = context.IsCancelled
                        ? cancelledEffect
                        : targetEffect;
                });

            if (queued)
            {
                return;
            }
        }

        _iosBlurAnimator = new UIViewPropertyAnimator(
            IosBlurAnimationDuration,
            UIViewAnimationCurve.EaseInOut,
            () => _iosBlurBackgroundView.Effect = targetEffect);
        _iosBlurAnimator.StartAnimation();
    }

    private UIView? GetBackdropView()
    {
        UIView[]? subviews = PresentationController?.ContainerView?.Subviews;
        if (subviews is null
            || subviews.Length == 0)
        {
            return null;
        }

        return subviews.FirstOrDefault(view =>
                   ReferenceEquals(view, _iosLeafTouchBlockerView) == false
                   && view.GestureRecognizers?.Any(static gesture => gesture is UITapGestureRecognizer) == true)
            ?? subviews.FirstOrDefault(view => ReferenceEquals(view, _iosLeafTouchBlockerView) == false)
            ?? subviews[0];
    }

    private void UpdateLargestUndimmedDetentIdentifier()
    {
        if (SheetPresentationController is null)
        {
            return;
        }

        if (_isModal == false
            || UsesUndimmedBackdropOnIos())
        {
            UISheetPresentationControllerDetent[] detents = SheetPresentationController.Detents;

            if (detents.Length == 0)
            {
                SheetPresentationController.LargestUndimmedDetentIdentifier = UISheetPresentationControllerDetentIdentifier.Unknown;
                return;
            }

            if ((OperatingSystem.IsIOSVersionAtLeast(16) || OperatingSystem.IsMacCatalystVersionAtLeast(16))
                && detents[^1].Identifier is string largestDetentIdentifierString
                && string.IsNullOrWhiteSpace(largestDetentIdentifierString) == false)
            {
                SetLargestUndimmedDetentIdentifier(SheetPresentationController, largestDetentIdentifierString);
                return;
            }

            SheetPresentationController.LargestUndimmedDetentIdentifier = detents.LargestDetentIdentifier();
            return;
        }

        SheetPresentationController.LargestUndimmedDetentIdentifier = UISheetPresentationControllerDetentIdentifier.Unknown;
    }

    private bool UsesUndimmedBackdropOnIos()
    {
        if (OperatingSystem.IsIOS() == false
            || OperatingSystem.IsMacCatalyst()
            || _isModal == false
            || SheetPresentationController is null)
        {
            return false;
        }

        UISheetPresentationControllerDetent[] detents = SheetPresentationController.Detents;
        return detents.Length > 0
            && detents.LargestDetentIdentifier() != UISheetPresentationControllerDetentIdentifier.Large;
    }

    private void StopAndDisposeIosBlurAnimator(bool finishCurrent)
    {
        if (_iosBlurAnimator is null)
        {
            return;
        }

        if (finishCurrent)
        {
            if (_iosBlurAnimator.State == UIViewAnimatingState.Active)
            {
                _iosBlurAnimator.StopAnimation(false);
                _iosBlurAnimator.FinishAnimation(UIViewAnimatingPosition.Current);
            }
            else if (_iosBlurAnimator.State == UIViewAnimatingState.Stopped)
            {
                _iosBlurAnimator.FinishAnimation(UIViewAnimatingPosition.Current);
            }
        }
        else
        {
            _iosBlurAnimator.StopAnimation(true);
        }

        _iosBlurAnimator.Dispose();
        _iosBlurAnimator = null;
    }

    /// <summary>
    /// Applies the specified background color to the bottom sheet view.
    /// </summary>
    private void ApplyBackgroundColor()
    {
        if (View is not null)
        {
            View.BackgroundColor = BackgroundColor;
        }
    }

    /// <summary>
    /// Calculates the peek height based on the given detent resolution context and the view's constraints.
    /// </summary>
    /// <param name="arg">The context providing detent resolution constraints.</param>
    /// <returns>The calculated peek height as a native float.</returns>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Is validated.")]
    private nfloat PeekHeightValue(IUISheetPresentationControllerDetentResolutionContext arg)
    {
        double peekHeight = _peekHeight;

        if (View?.Window is not null
            && peekHeight > 0)
        {
            peekHeight += View.Window.SafeAreaInsets.Bottom;
        }

        if (OperatingSystem.IsMacCatalyst()
            || (OperatingSystem.IsIOS()
                && OperatingSystem.IsIOSVersionAtLeast(16)))
        {
            peekHeight = peekHeight <= arg.MaximumDetentValue ? peekHeight : arg.MaximumDetentValue;
        }

        return new(peekHeight);
    }

    /// <summary>
    /// Calculates the content height value for the bottom sheet based on the specified resolution context.
    /// Takes into account the safe area insets, platform compatibility, and maximum detent value constraints.
    /// </summary>
    /// <param name="arg">The context used to resolve detent properties, providing relevant detent configuration information.</param>
    /// <returns>The calculated content height as a <see cref="nfloat"/> value.</returns>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Is validated.")]
    private nfloat ContentHeightValue(IUISheetPresentationControllerDetentResolutionContext arg)
    {
        double height = FitToContentCalculation?.Invoke() ?? 0;

        if (OperatingSystem.IsMacCatalyst()
            || (OperatingSystem.IsIOS()
                && OperatingSystem.IsIOSVersionAtLeast(16)))
        {
            height = height <= arg.MaximumDetentValue ? height : arg.MaximumDetentValue;
        }

        return new nfloat(height);
    }

    /// <summary>
    /// Called when the state of the bottom sheet changes.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event arguments.</param>
    private void BottomSheetDelegateOnStateChanged(object? sender, BottomSheetStateChangedEventArgs e)
    {
        if (ValidateState(e.NewState, e.OldState) == false)
        {
            return;
        }

        _eventManager.RaiseEvent(
            this,
            e,
            nameof(StateChanged));
    }

    /// <summary>
    /// Ensures a large detent is added to the provided list of detents if necessary based on the current
    /// configuration of the bottom sheet. This is required to accommodate scenarios where UIKit requires
    /// a native large detent as an undimmed sentinel, especially when using custom-only detents.
    /// </summary>
    /// <param name="detents">A list of <see cref="UISheetPresentationControllerDetent"/> to potentially modify
    /// by adding a large detent as a sentinel if required.</param>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Is validated.")]
    private void AddLargeDetentIfNecessary(List<UISheetPresentationControllerDetent> detents)
    {
        if (OperatingSystem.IsMacCatalyst()
            || (OperatingSystem.IsIOS()
                && OperatingSystem.IsIOSVersionAtLeast(16)))
        {
            return;
        }

        _addedLargeDetentSentinelForCustomDetent = false;

        bool isOnlyPeekState = _sizeMode == BottomSheetSizeMode.States
           && detents.Count == 1
           && detents[0].Identifier == PeekDetentId;

        bool shouldAddLargeDetentSentinelForCustomDetent = IsModal == false
           && (isOnlyPeekState
               || _sizeMode == BottomSheetSizeMode.FitToContent);

        if (!shouldAddLargeDetentSentinelForCustomDetent)
        {
            return;
        }

        // UIKit cannot undim a custom-only detent, so keep a native large detent as the undimmed sentinel.
        detents.Add(_largeDetent);

        _addedLargeDetentSentinelForCustomDetent = true;
    }

    /// <summary>
    /// Validates the transition between two <see cref="BottomSheetState"/> values, ensuring that the new state adheres to the component's constraints.
    /// </summary>
    /// <param name="newState">The new <see cref="BottomSheetState"/> to which the bottom sheet is attempting to transition.</param>
    /// <param name="oldState">The previous <see cref="BottomSheetState"/> from which the bottom sheet is transitioning.</param>
    /// <returns>
    /// A boolean value indicating whether the transition to the new state is valid. Returns <c>true</c> if the transition is allowed, otherwise <c>false</c>.
    /// </returns>
    private bool ValidateState(BottomSheetState newState, BottomSheetState oldState)
    {
        // ReSharper disable once ReplaceWithSingleAssignment.True
        bool isNewStateValid = true;

        if (newState == BottomSheetState.Large
            && _isRestoringOldState == false
            && _addedLargeDetentSentinelForCustomDetent)
        {
            isNewStateValid = false;
        }

        if (isNewStateValid == false)
        {
            RestoreOldState(oldState);
        }

        return isNewStateValid;
    }

    /// <summary>
    /// Restores the previous state of the bottom sheet to the specified <see cref="BottomSheetState"/> value.
    /// This method sets the <see cref="State"/> property to the provided state and ensures that the
    /// restoration process is tracked to prevent conflicts with other state changes.
    /// </summary>
    /// <param name="oldState">The previous <see cref="BottomSheetState"/> to restore.</param>
    private void RestoreOldState(BottomSheetState oldState)
    {
        _isRestoringOldState = true;
        State = oldState;
        _isRestoringOldState = false;
    }

    /// <summary>
    /// Handles the confirmation logic when a bottom sheet is about to be dismissed.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event arguments.</param>
    private void BottomSheetDelegateOnConfirmDismiss(object? sender, EventArgs e)
    {
        if (ModalInPresentation || _isClosing || IsBeingDismissed)
        {
            return;
        }

        if (_isOpening || IsBeingPresented || IsOpen == false)
        {
            _cancelRequestedDuringPresentation = true;
            return;
        }

        _eventManager.RaiseEvent(
            this,
            e,
            nameof(Canceled));
    }

    /// <summary>
    /// Configures the available states of the bottom sheet by setting its detents.
    /// Each detent represents a predefined height or state that the bottom sheet can occupy.
    /// </summary>
    /// <param name="states">A collection of <see cref="BottomSheetState"/> values that define the possible states of the bottom sheet.</param>
    private void SetDetents(ICollection<BottomSheetState> states)
    {
        SheetPresentationController?.AnimateChanges(() =>
        {
            List<UISheetPresentationControllerDetent> detents = states
                .Select(x =>
                {
                    UISheetPresentationControllerDetent detent = x switch
                    {
                        BottomSheetState.Peek => _peekDetent,
                        BottomSheetState.Medium => _mediumDetent,
                        _ => _largeDetent,
                    };

                    return detent;
                })
                .ToList();

            AddLargeDetentIfNecessary(detents);

            SheetPresentationController.Detents = detents.ToArray();
            SheetPresentationController.SelectedDetentIdentifier = State.ToPlatformState();
        });
    }

    /// <summary>
    /// Updates the detents of the <see cref="BottomSheet"/> based on the current size mode.
    /// If the size mode is set to <see cref="BottomSheetSizeMode.States"/>, the available detents are updated
    /// using the configured states in the <see cref="States"/> collection. For other modes, it resets
    /// to the current size mode.
    /// </summary>
    private void RefreshDetents()
    {
        if (_sizeMode == BottomSheetSizeMode.States)
        {
            SetDetents(States);
        }
        else
        {
            SizeMode = _sizeMode;
        }
    }
}
