#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <objc/runtime.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
@import UniformTypeIdentifiers;

// Godot 4.5.1-stable globals (platform/ios/main_ios.mm).
// GDTAppDelegateService passes (gargc, gargv) directly into apple_embedded_main(),
// which forwards "--main-pack <path>" to Main::setup() even in template_release builds.
extern int gargc;
extern char **gargv;

static const unsigned long long kSts2MinPckBytes = 10ULL * 1024ULL * 1024ULL;
static const NSUInteger kSts2CopyBufferSize = 256U * 1024U;

static BOOL sGodotBooted = NO;

static id sPendingService = nil;
static UIApplication *sPendingApplication = nil;
static NSDictionary *sPendingLaunchOptions = nil;
static UIWindow *sSetupWindow = nil;

static char *sArgv[64];
static char sPackPath[1024];
static char sMainPackFlag[] = "--main-pack";
static char sFallbackExe[] = "sts2";

typedef BOOL (*Sts2DidFinishLaunchingIMP)(id, SEL, UIApplication *, NSDictionary *);
typedef void (*Sts2AppLifecycleIMP)(id, SEL, UIApplication *);

static Sts2DidFinishLaunchingIMP sOrigDidFinishLaunching = NULL;
static Sts2AppLifecycleIMP sOrigWillResignActive = NULL;
static Sts2AppLifecycleIMP sOrigDidBecomeActive = NULL;
static Sts2AppLifecycleIMP sOrigDidEnterBackground = NULL;
static Sts2AppLifecycleIMP sOrigWillEnterForeground = NULL;
static Sts2AppLifecycleIMP sOrigDidReceiveMemoryWarning = NULL;
static Sts2AppLifecycleIMP sOrigWillTerminate = NULL;

static NSString *sts2_documents_dir(void) {
    NSArray<NSString *> *dirs = NSSearchPathForDirectoriesInDomains(NSDocumentDirectory, NSUserDomainMask, YES);
    return dirs.firstObject;
}

static NSString *sts2_documents_pck_path(void) {
    NSString *docs = sts2_documents_dir();
    return docs.length > 0 ? [docs stringByAppendingPathComponent:@"sts2.pck"] : nil;
}

static void sts2_exclude_from_backup(NSString *path) {
    if (path.length == 0) {
        return;
    }
    NSURL *url = [NSURL fileURLWithPath:path];
    NSError *err = nil;
    if (![url setResourceValue:@YES forKey:NSURLIsExcludedFromBackupKey error:&err]) {
        NSLog(@"[Sts2PckLoader] Failed to set NSURLIsExcludedFromBackupKey on %@: %@", path, err);
    }
}

static BOOL sts2_check_magic(const uint8_t hdr[4], NSString **outError) {
    if (hdr[0] == 'G' && hdr[1] == 'D' && hdr[2] == 'P' && hdr[3] == 'C') {
        return YES;
    }
    if (hdr[0] == 'P' && hdr[1] == 'K' && hdr[2] == 0x03 && hdr[3] == 0x04) {
        if (outError) {
            *outError = @"Tệp sts2.pck là file nén .zip (PK..). Hãy giải nén để lấy file sts2.pck thật (header GDPC).\n"
                        @"(File is a .zip archive; please unzip to extract sts2.pck.)";
        }
        return NO;
    }
    if (outError) {
        *outError = @"Tệp sts2.pck không hợp lệ (4 byte đầu không phải GDPC).\n"
                    @"(Invalid sts2.pck: missing GDPC header.)";
    }
    return NO;
}

static BOOL sts2_validate_pck_file(NSString *path, NSString **outError) {
    if (path.length == 0) {
        return NO;
    }
    NSFileManager *fm = [NSFileManager defaultManager];
    BOOL isDir = NO;
    if (![fm fileExistsAtPath:path isDirectory:&isDir] || isDir) {
        return NO;
    }

    NSError *attrErr = nil;
    NSDictionary<NSFileAttributeKey, id> *attrs = [fm attributesOfItemAtPath:path error:&attrErr];
    unsigned long long fileSize = [attrs fileSize];

    NSFileHandle *fh = [NSFileHandle fileHandleForReadingAtPath:path];
    if (!fh) {
        if (outError) {
            *outError = @"Không thể đọc tệp sts2.pck.\n(Cannot open sts2.pck for reading.)";
        }
        return NO;
    }
    NSData *head = [fh readDataOfLength:4];
    [fh closeFile];

    if (head.length < 4) {
        if (outError) {
            *outError = @"Tệp sts2.pck bị rỗng hoặc chưa chép xong (< 4 byte).\n"
                        @"(sts2.pck is empty or incomplete.)";
        }
        return NO;
    }

    uint8_t magic[4] = {0, 0, 0, 0};
    [head getBytes:magic length:4];
    if (!sts2_check_magic(magic, outError)) {
        return NO;
    }

    if (fileSize < kSts2MinPckBytes) {
        if (outError) {
            double mb = (double)fileSize / (1024.0 * 1024.0);
            *outError = [NSString stringWithFormat:
                @"Tệp sts2.pck quá nhỏ (%.1f MB < 10 MB) — có thể quá trình chép chưa hoàn tất.\n"
                @"(sts2.pck is too small: %.1f MB < 10 MB.)", mb, mb];
        }
        return NO;
    }

    return YES;
}

static NSString *sts2_resolve_pck_path(BOOL *outIsExternal, NSString **outError) {
    if (outIsExternal) {
        *outIsExternal = NO;
    }
    if (outError) {
        *outError = nil;
    }

    NSString *docsError = nil;
    NSString *docsPath = sts2_documents_pck_path();
    if (docsPath.length > 0 && [[NSFileManager defaultManager] fileExistsAtPath:docsPath]) {
        if (sts2_validate_pck_file(docsPath, &docsError)) {
            sts2_exclude_from_backup(docsPath);
            if (outIsExternal) {
                *outIsExternal = YES;
            }
            return docsPath;
        }
    }

    NSString *bundlePath = [[NSBundle mainBundle] pathForResource:@"sts2" ofType:@"pck"];
    if (bundlePath.length > 0 && sts2_validate_pck_file(bundlePath, NULL)) {
        if (outIsExternal) {
            *outIsExternal = NO;
        }
        return bundlePath;
    }

    if (outError && docsError != nil) {
        *outError = docsError;
    }
    return nil;
}

static BOOL sts2_inject_main_pack_arg(NSString *pckPath) {
    const char *utf8 = [pckPath fileSystemRepresentation];
    if (!utf8 || utf8[0] == '\0') {
        NSLog(@"[Sts2PckLoader] Empty fileSystemRepresentation for pckPath");
        return NO;
    }
    size_t len = strlcpy(sPackPath, utf8, sizeof(sPackPath));
    if (len >= sizeof(sPackPath)) {
        NSLog(@"[Sts2PckLoader] Pack path too long (%zu >= %zu)", len, sizeof(sPackPath));
        return NO;
    }

    int outIdx = 0;
    if (gargc > 0 && gargv != NULL) {
        for (int i = 0; i < gargc && outIdx < 61; i++) {
            if (gargv[i] != NULL && strcmp(gargv[i], "--main-pack") == 0) {
                // Skip any pre-existing --main-pack and its value.
                i++;
                continue;
            }
            sArgv[outIdx++] = gargv[i];
        }
    }
    if (outIdx == 0) {
        sArgv[outIdx++] = sFallbackExe;
    }

    sArgv[outIdx++] = sMainPackFlag;
    sArgv[outIdx++] = sPackPath;
    sArgv[outIdx] = NULL;

    gargc = outIdx;
    gargv = sArgv;
    NSLog(@"[Sts2PckLoader] Injected --main-pack %s (gargc=%d)", sPackPath, gargc);
    return YES;
}

static void sts2_boot_godot_from_setup(NSString *pckPath, BOOL isExternal);

@interface Sts2PckSetupViewController : UIViewController <UIDocumentPickerDelegate>
@property (nonatomic, strong) UILabel *statusLabel;
@property (nonatomic, strong) UIProgressView *progressView;
@property (nonatomic, strong) UIButton *pickButton;
@property (nonatomic, strong) UIButton *recheckButton;
@property (nonatomic, assign) BOOL busy;
@property (nonatomic, copy) NSString *initialError;
- (instancetype)initWithInitialError:(NSString *)initialError;
@end

@implementation Sts2PckSetupViewController

- (instancetype)initWithInitialError:(NSString *)initialError {
    self = [super initWithNibName:nil bundle:nil];
    if (self) {
        _initialError = [initialError copy];
    }
    return self;
}

- (void)dealloc {
    [[NSNotificationCenter defaultCenter] removeObserver:self];
}

- (BOOL)prefersStatusBarHidden {
    return YES;
}

- (UIInterfaceOrientationMask)supportedInterfaceOrientations {
    return UIInterfaceOrientationMaskAll;
}

- (void)viewDidLoad {
    [super viewDidLoad];
    self.view.backgroundColor = [UIColor colorWithRed:0.08 green:0.09 blue:0.12 alpha:1.0];

    UIScrollView *scroll = [[UIScrollView alloc] init];
    scroll.translatesAutoresizingMaskIntoConstraints = NO;
    scroll.alwaysBounceVertical = YES;
    [self.view addSubview:scroll];

    UIView *contentView = [[UIView alloc] init];
    contentView.translatesAutoresizingMaskIntoConstraints = NO;
    [scroll addSubview:contentView];

    UIStackView *stack = [[UIStackView alloc] init];
    stack.translatesAutoresizingMaskIntoConstraints = NO;
    stack.axis = UILayoutConstraintAxisVertical;
    stack.alignment = UIStackViewAlignmentFill;
    stack.spacing = 12.0;
    [contentView addSubview:stack];

    UILabel *titleLabel = [[UILabel alloc] init];
    titleLabel.text = @"Slay the Spire 2 · Thiếu tệp dữ liệu (sts2.pck)";
    titleLabel.font = [UIFont boldSystemFontOfSize:20.0];
    titleLabel.textColor = [UIColor colorWithRed:0.96 green:0.84 blue:0.48 alpha:1.0];
    titleLabel.textAlignment = NSTextAlignmentCenter;
    titleLabel.numberOfLines = 0;
    [stack addArrangedSubview:titleLabel];

    UILabel *guideLabel = [[UILabel alloc] init];
    guideLabel.text =
        @"Cách 1: Mở ứng dụng Tệp (Files) → Trên iPhone của tôi → Slay the Spire 2, "
        @"chép file sts2.pck vào đó rồi bấm \"Kiểm tra lại\".\n"
        @"Cách 2: Bấm \"Chọn tệp sts2.pck...\" bên dưới để nhập trực tiếp từ app Tệp / iCloud.\n"
        @"(Place your sts2.pck into On My iPhone / Slay the Spire 2, or pick it directly below.)";
    guideLabel.font = [UIFont systemFontOfSize:14.0];
    guideLabel.textColor = [UIColor colorWithWhite:0.88 alpha:1.0];
    guideLabel.textAlignment = NSTextAlignmentCenter;
    guideLabel.numberOfLines = 0;
    [stack addArrangedSubview:guideLabel];

    self.statusLabel = [[UILabel alloc] init];
    self.statusLabel.font = [UIFont systemFontOfSize:13.0 weight:UIFontWeightMedium];
    self.statusLabel.textAlignment = NSTextAlignmentCenter;
    self.statusLabel.numberOfLines = 0;
    if (self.initialError.length > 0) {
        self.statusLabel.text = self.initialError;
        self.statusLabel.textColor = [UIColor colorWithRed:1.0 green:0.55 blue:0.45 alpha:1.0];
    } else {
        self.statusLabel.text = @"Chưa tìm thấy Documents/sts2.pck.";
        self.statusLabel.textColor = [UIColor colorWithWhite:0.70 alpha:1.0];
    }
    [stack addArrangedSubview:self.statusLabel];

    self.progressView = [[UIProgressView alloc] initWithProgressViewStyle:UIProgressViewStyleDefault];
    self.progressView.progress = 0.0f;
    self.progressView.hidden = YES;
    self.progressView.progressTintColor = [UIColor colorWithRed:0.94 green:0.76 blue:0.32 alpha:1.0];
    self.progressView.trackTintColor = [UIColor colorWithWhite:0.25 alpha:1.0];
    [stack addArrangedSubview:self.progressView];

    UIStackView *buttonRow = [[UIStackView alloc] init];
    buttonRow.axis = UILayoutConstraintAxisHorizontal;
    buttonRow.distribution = UIStackViewDistributionFillEqually;
    buttonRow.spacing = 12.0;

    self.pickButton = [self makeButtonWithTitle:@"Chọn tệp sts2.pck..."
                                     background:[UIColor colorWithRed:0.20 green:0.48 blue:0.78 alpha:1.0]
                                         action:@selector(onPickTapped)];
    self.recheckButton = [self makeButtonWithTitle:@"Kiểm tra lại (Đã copy vào Tệp)"
                                        background:[UIColor colorWithRed:0.22 green:0.56 blue:0.36 alpha:1.0]
                                            action:@selector(onRecheckTapped)];
    [buttonRow addArrangedSubview:self.pickButton];
    [buttonRow addArrangedSubview:self.recheckButton];
    [stack addArrangedSubview:buttonRow];

    UILayoutGuide *safe = self.view.safeAreaLayoutGuide;
    NSLayoutConstraint *widthPref = [stack.widthAnchor constraintEqualToAnchor:contentView.widthAnchor constant:-40.0];
    widthPref.priority = UILayoutPriorityDefaultHigh;
    NSLayoutConstraint *centerYPref = [stack.centerYAnchor constraintEqualToAnchor:contentView.centerYAnchor];
    centerYPref.priority = UILayoutPriorityDefaultHigh;

    [NSLayoutConstraint activateConstraints:@[
        [scroll.topAnchor constraintEqualToAnchor:safe.topAnchor],
        [scroll.bottomAnchor constraintEqualToAnchor:safe.bottomAnchor],
        [scroll.leadingAnchor constraintEqualToAnchor:safe.leadingAnchor],
        [scroll.trailingAnchor constraintEqualToAnchor:safe.trailingAnchor],

        [contentView.topAnchor constraintEqualToAnchor:scroll.contentLayoutGuide.topAnchor],
        [contentView.bottomAnchor constraintEqualToAnchor:scroll.contentLayoutGuide.bottomAnchor],
        [contentView.leadingAnchor constraintEqualToAnchor:scroll.contentLayoutGuide.leadingAnchor],
        [contentView.trailingAnchor constraintEqualToAnchor:scroll.contentLayoutGuide.trailingAnchor],
        [contentView.widthAnchor constraintEqualToAnchor:scroll.frameLayoutGuide.widthAnchor],
        [contentView.heightAnchor constraintGreaterThanOrEqualToAnchor:scroll.frameLayoutGuide.heightAnchor],

        [stack.topAnchor constraintGreaterThanOrEqualToAnchor:contentView.topAnchor constant:16.0],
        [stack.bottomAnchor constraintLessThanOrEqualToAnchor:contentView.bottomAnchor constant:-16.0],
        [stack.leadingAnchor constraintGreaterThanOrEqualToAnchor:contentView.leadingAnchor constant:20.0],
        [stack.trailingAnchor constraintLessThanOrEqualToAnchor:contentView.trailingAnchor constant:-20.0],
        [stack.centerXAnchor constraintEqualToAnchor:contentView.centerXAnchor],
        centerYPref,
        [stack.widthAnchor constraintLessThanOrEqualToConstant:640.0],
        widthPref,
    ]];

    [[NSNotificationCenter defaultCenter] addObserver:self
                                             selector:@selector(onAppDidBecomeActive)
                                                 name:UIApplicationDidBecomeActiveNotification
                                               object:nil];
}

- (UIButton *)makeButtonWithTitle:(NSString *)title background:(UIColor *)color action:(SEL)action {
    UIButton *btn = [UIButton buttonWithType:UIButtonTypeSystem];
    [btn setTitle:title forState:UIControlStateNormal];
    [btn setTitleColor:[UIColor whiteColor] forState:UIControlStateNormal];
    [btn setTitleColor:[UIColor colorWithWhite:0.7 alpha:1.0] forState:UIControlStateDisabled];
    btn.titleLabel.font = [UIFont boldSystemFontOfSize:15.0];
    btn.titleLabel.numberOfLines = 2;
    btn.titleLabel.textAlignment = NSTextAlignmentCenter;
    btn.backgroundColor = color;
    btn.layer.cornerRadius = 10.0;
    btn.contentEdgeInsets = UIEdgeInsetsMake(12.0, 12.0, 12.0, 12.0);
    [btn addTarget:self action:action forControlEvents:UIControlEventTouchUpInside];
    return btn;
}

- (void)setBusyState:(BOOL)busy {
    self.busy = busy;
    self.pickButton.enabled = !busy;
    self.recheckButton.enabled = !busy;
    self.pickButton.alpha = busy ? 0.5 : 1.0;
    self.recheckButton.alpha = busy ? 0.5 : 1.0;
}

- (void)updateStatus:(NSString *)text color:(UIColor *)color {
    self.statusLabel.text = text;
    self.statusLabel.textColor = color;
}

- (void)onAppDidBecomeActive {
    if (sGodotBooted || self.busy) {
        return;
    }
    BOOL isExternal = NO;
    NSString *err = nil;
    NSString *path = sts2_resolve_pck_path(&isExternal, &err);
    if (path.length > 0) {
        [self updateStatus:@"Đã phát hiện sts2.pck hợp lệ! Bấm \"Kiểm tra lại\" để vào game."
                     color:[UIColor colorWithRed:0.55 green:0.92 blue:0.62 alpha:1.0]];
    } else if (err.length > 0) {
        [self updateStatus:err
                     color:[UIColor colorWithRed:1.0 green:0.55 blue:0.45 alpha:1.0]];
    }
}

- (void)onRecheckTapped {
    if (self.busy || sGodotBooted) {
        return;
    }
    BOOL isExternal = NO;
    NSString *err = nil;
    NSString *path = sts2_resolve_pck_path(&isExternal, &err);
    if (path.length > 0) {
        [self setBusyState:YES];
        [self updateStatus:@"Tìm thấy sts2.pck hợp lệ! Đang khởi động game..."
                     color:[UIColor colorWithRed:0.55 green:0.92 blue:0.62 alpha:1.0]];
        sts2_boot_godot_from_setup(path, isExternal);
        return;
    }
    if (err.length > 0) {
        [self updateStatus:err
                     color:[UIColor colorWithRed:1.0 green:0.55 blue:0.45 alpha:1.0]];
    } else {
        [self updateStatus:@"Vẫn chưa thấy sts2.pck trong Trên iPhone của tôi / Slay the Spire 2."
                     color:[UIColor colorWithRed:1.0 green:0.78 blue:0.40 alpha:1.0]];
    }
}

- (void)onPickTapped {
    if (self.busy || sGodotBooted) {
        return;
    }
    NSArray<UTType *> *types = @[UTTypeItem, UTTypeData];
    UIDocumentPickerViewController *picker =
        [[UIDocumentPickerViewController alloc] initForOpeningContentTypes:types asCopy:NO];
    picker.delegate = self;
    picker.allowsMultipleSelection = NO;
    [self presentViewController:picker animated:YES completion:nil];
}

- (void)documentPickerWasCancelled:(UIDocumentPickerViewController *)controller {
    if (!self.busy) {
        [self updateStatus:@"Đã hủy chọn tệp." color:[UIColor colorWithWhite:0.70 alpha:1.0]];
    }
}

- (void)documentPicker:(UIDocumentPickerViewController *)controller
    didPickDocumentsAtURLs:(NSArray<NSURL *> *)urls {
    NSURL *srcURL = urls.firstObject;
    if (!srcURL) {
        return;
    }

    [self setBusyState:YES];
    self.progressView.hidden = NO;
    self.progressView.progress = 0.0f;
    [self updateStatus:@"Đang kiểm tra và sao chép sts2.pck..."
                 color:[UIColor colorWithWhite:0.90 alpha:1.0]];

    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        [self importPickedFileAtURL:srcURL];
    });
}

- (void)importPickedFileAtURL:(NSURL *)srcURL {
    BOOL accessed = [srcURL startAccessingSecurityScopedResource];
    NSString *docsDir = sts2_documents_dir();
    NSString *tmpPath = docsDir.length > 0 ? [docsDir stringByAppendingPathComponent:@"sts2.pck.tmp"] : nil;
    NSString *finalPath = sts2_documents_pck_path();

    NSString *errorMsg = nil;
    BOOL success = NO;
    uint8_t *buffer = NULL;
    NSInputStream *inStream = nil;
    NSOutputStream *outStream = nil;

    @try {
        if (tmpPath.length == 0 || finalPath.length == 0) {
            errorMsg = @"Không xác định được thư mục Documents.";
        } else if ([[srcURL.path stringByStandardizingPath] isEqualToString:[finalPath stringByStandardizingPath]]) {
            NSString *valErr = nil;
            if (sts2_validate_pck_file(finalPath, &valErr)) {
                sts2_exclude_from_backup(finalPath);
                success = YES;
            } else {
                errorMsg = valErr ?: @"Tệp Documents/sts2.pck không hợp lệ.";
            }
        } else {
            NSNumber *sizeNum = nil;
            [srcURL getResourceValue:&sizeNum forKey:NSURLFileSizeKey error:nil];
            unsigned long long expectedSize = sizeNum ? [sizeNum unsignedLongLongValue] : 0ULL;
            if (expectedSize > 0ULL && expectedSize < kSts2MinPckBytes) {
                double mb = (double)expectedSize / (1024.0 * 1024.0);
                errorMsg = [NSString stringWithFormat:
                    @"Tệp đã chọn quá nhỏ (%.1f MB < 10 MB).\n(Selected file is too small: %.1f MB.)",
                    mb, mb];
            }
        }

        if (!success && !errorMsg) {
            [[NSFileManager defaultManager] removeItemAtPath:tmpPath error:nil];
            inStream = [NSInputStream inputStreamWithURL:srcURL];
            outStream = [NSOutputStream outputStreamToFileAtPath:tmpPath append:NO];
            if (!inStream || !outStream) {
                errorMsg = @"Không thể mở luồng đọc/ghi tệp.\n(Failed to open file streams.)";
            }
        }

        if (!success && !errorMsg) {
            [inStream open];
            [outStream open];

            buffer = (uint8_t *)malloc(kSts2CopyBufferSize);
            if (!buffer) {
                errorMsg = @"Không đủ bộ nhớ đệm khi chép tệp.\n(Out of memory allocating copy buffer.)";
            } else {
                NSNumber *sizeNum = nil;
                [srcURL getResourceValue:&sizeNum forKey:NSURLFileSizeKey error:nil];
                unsigned long long expectedSize = sizeNum ? [sizeNum unsignedLongLongValue] : 0ULL;

                unsigned long long totalWritten = 0ULL;
                uint8_t headerBytes[4] = {0, 0, 0, 0};
                NSUInteger headerFilled = 0;
                BOOL headerChecked = NO;
                NSTimeInterval lastUiTick = 0.0;

                while (YES) {
                    NSInteger bytesRead = [inStream read:buffer maxLength:kSts2CopyBufferSize];
                    if (bytesRead < 0) {
                        errorMsg = [NSString stringWithFormat:@"Lỗi đọc tệp nguồn: %@",
                                    inStream.streamError.localizedDescription ?: @"unknown"];
                        break;
                    }
                    if (bytesRead == 0) {
                        break;
                    }

                    if (!headerChecked) {
                        NSUInteger need = 4 - headerFilled;
                        NSUInteger take = ((NSUInteger)bytesRead < need) ? (NSUInteger)bytesRead : need;
                        memcpy(headerBytes + headerFilled, buffer, take);
                        headerFilled += take;
                        if (headerFilled == 4) {
                            headerChecked = YES;
                            NSString *magicErr = nil;
                            if (!sts2_check_magic(headerBytes, &magicErr)) {
                                errorMsg = magicErr;
                                break;
                            }
                        }
                    }

                    NSInteger offset = 0;
                    while (offset < bytesRead) {
                        NSInteger written = [outStream write:(buffer + offset) maxLength:(NSUInteger)(bytesRead - offset)];
                        if (written <= 0) {
                            errorMsg = [NSString stringWithFormat:@"Lỗi ghi Documents/sts2.pck.tmp (hết dung lượng?): %@",
                                        outStream.streamError.localizedDescription ?: @"write failed"];
                            break;
                        }
                        offset += written;
                        totalWritten += (unsigned long long)written;
                    }
                    if (errorMsg) {
                        break;
                    }

                    NSTimeInterval now = [NSProcessInfo processInfo].systemUptime;
                    if (now - lastUiTick >= 0.1) {
                        lastUiTick = now;
                        unsigned long long writtenCopy = totalWritten;
                        float ratio = (expectedSize > 0ULL) ? (float)((double)writtenCopy / (double)expectedSize) : 0.0f;
                        if (ratio > 1.0f) {
                            ratio = 1.0f;
                        }
                        dispatch_async(dispatch_get_main_queue(), ^{
                            self.progressView.progress = ratio;
                            double mbDone = (double)writtenCopy / (1024.0 * 1024.0);
                            if (expectedSize > 0ULL) {
                                double mbTotal = (double)expectedSize / (1024.0 * 1024.0);
                                [self updateStatus:[NSString stringWithFormat:@"Đang sao chép sts2.pck... %.0f%% (%.0f / %.0f MB)",
                                                    ratio * 100.0f, mbDone, mbTotal]
                                             color:[UIColor colorWithWhite:0.90 alpha:1.0]];
                            } else {
                                [self updateStatus:[NSString stringWithFormat:@"Đang sao chép sts2.pck... %.0f MB", mbDone]
                                             color:[UIColor colorWithWhite:0.90 alpha:1.0]];
                            }
                        });
                    }
                }
            }

            [inStream close];
            [outStream close];
            inStream = nil;
            outStream = nil;
        }

        if (!success && !errorMsg) {
            NSString *valErr = nil;
            if (!sts2_validate_pck_file(tmpPath, &valErr)) {
                errorMsg = valErr ?: @"Tệp sau khi sao chép không hợp lệ.";
            } else {
                if (rename(tmpPath.fileSystemRepresentation, finalPath.fileSystemRepresentation) != 0) {
                    errorMsg = @"Không thể lưu tệp vào Documents/sts2.pck (rename thất bại).";
                } else {
                    sts2_exclude_from_backup(finalPath);
                    success = YES;
                }
            }
        }
    } @finally {
        if (inStream) {
            [inStream close];
        }
        if (outStream) {
            [outStream close];
        }
        if (buffer) {
            free(buffer);
        }
        if (!success && tmpPath.length > 0) {
            [[NSFileManager defaultManager] removeItemAtPath:tmpPath error:nil];
        }
        if (accessed) {
            [srcURL stopAccessingSecurityScopedResource];
        }
    }

    dispatch_async(dispatch_get_main_queue(), ^{
        if (success) {
            self.progressView.progress = 1.0f;
            [self updateStatus:@"Hoàn tất! Đang khởi động Slay the Spire 2..."
                         color:[UIColor colorWithRed:0.55 green:0.92 blue:0.62 alpha:1.0]];
            sts2_boot_godot_from_setup(finalPath, YES);
        } else {
            self.progressView.hidden = YES;
            [self setBusyState:NO];
            [self updateStatus:(errorMsg ?: @"Sao chép thất bại.")
                         color:[UIColor colorWithRed:1.0 green:0.55 blue:0.45 alpha:1.0]];
        }
    });
}

@end

static void sts2_boot_godot_from_setup(NSString *pckPath, BOOL isExternal) {
    if (sGodotBooted) {
        return;
    }
    if (isExternal) {
        sts2_exclude_from_backup(pckPath);
        if (!sts2_inject_main_pack_arg(pckPath)) {
            return;
        }
    }

    id svc = sPendingService;
    UIApplication *app = sPendingApplication;
    NSDictionary *opts = sPendingLaunchOptions;
    sPendingService = nil;
    sPendingApplication = nil;
    sPendingLaunchOptions = nil;

    if (sSetupWindow) {
        sSetupWindow.hidden = YES;
        sSetupWindow.rootViewController = nil;
        sSetupWindow = nil;
    }

    sGodotBooted = YES;
    if (sOrigDidFinishLaunching && svc) {
        sOrigDidFinishLaunching(svc, @selector(application:didFinishLaunchingWithOptions:), app, opts);
    }
}

static BOOL sts2_didFinishLaunching(id self, SEL _cmd, UIApplication *application, NSDictionary *launchOptions) {
    BOOL isExternal = NO;
    NSString *errMsg = nil;
    NSString *pckPath = sts2_resolve_pck_path(&isExternal, &errMsg);

    if (pckPath.length > 0) {
        if (isExternal) {
            sts2_inject_main_pack_arg(pckPath);
        }
        sGodotBooted = YES;
        return sOrigDidFinishLaunching ? sOrigDidFinishLaunching(self, _cmd, application, launchOptions) : YES;
    }

    NSLog(@"[Sts2PckLoader] No valid sts2.pck found; presenting BYOA setup UI.");
    sPendingService = self;
    sPendingApplication = application;
    sPendingLaunchOptions = [launchOptions copy];

    CGRect bounds = [UIScreen mainScreen].bounds;
    UIWindow *win = [[UIWindow alloc] initWithFrame:bounds];
    win.rootViewController = [[Sts2PckSetupViewController alloc] initWithInitialError:errMsg];
    [win makeKeyAndVisible];
    sSetupWindow = win;
    return YES;
}

static void sts2_willResignActive(id self, SEL _cmd, UIApplication *application) {
    if (!sGodotBooted) return;
    if (sOrigWillResignActive) sOrigWillResignActive(self, _cmd, application);
}

static void sts2_didBecomeActive(id self, SEL _cmd, UIApplication *application) {
    if (!sGodotBooted) return;
    if (sOrigDidBecomeActive) sOrigDidBecomeActive(self, _cmd, application);
}

static void sts2_didEnterBackground(id self, SEL _cmd, UIApplication *application) {
    if (!sGodotBooted) return;
    if (sOrigDidEnterBackground) sOrigDidEnterBackground(self, _cmd, application);
}

static void sts2_willEnterForeground(id self, SEL _cmd, UIApplication *application) {
    if (!sGodotBooted) return;
    if (sOrigWillEnterForeground) sOrigWillEnterForeground(self, _cmd, application);
}

static void sts2_didReceiveMemoryWarning(id self, SEL _cmd, UIApplication *application) {
    if (!sGodotBooted) return;
    if (sOrigDidReceiveMemoryWarning) sOrigDidReceiveMemoryWarning(self, _cmd, application);
}

static void sts2_willTerminate(id self, SEL _cmd, UIApplication *application) {
    if (!sGodotBooted) return;
    if (sOrigWillTerminate) sOrigWillTerminate(self, _cmd, application);
}

static void sts2_replace_method(Class cls, SEL sel, IMP replacement, IMP *outOrig) {
    Method m = class_getInstanceMethod(cls, sel);
    if (!m) {
        return;
    }
    const char *types = method_getTypeEncoding(m);
    if (class_addMethod(cls, sel, replacement, types)) {
        *outOrig = method_getImplementation(m);
    } else {
        *outOrig = method_setImplementation(m, replacement);
    }
}

@interface Sts2PckLoader : NSObject
@end

@implementation Sts2PckLoader

+ (void)load {
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        Class svcClass = NSClassFromString(@"GDTAppDelegateService");
        if (!svcClass) {
            NSLog(@"[Sts2PckLoader] GDTAppDelegateService not found; BYOA external pck hook disabled.");
            return;
        }
        sts2_replace_method(svcClass,
                            @selector(application:didFinishLaunchingWithOptions:),
                            (IMP)sts2_didFinishLaunching,
                            (IMP *)&sOrigDidFinishLaunching);
        sts2_replace_method(svcClass,
                            @selector(applicationWillResignActive:),
                            (IMP)sts2_willResignActive,
                            (IMP *)&sOrigWillResignActive);
        sts2_replace_method(svcClass,
                            @selector(applicationDidBecomeActive:),
                            (IMP)sts2_didBecomeActive,
                            (IMP *)&sOrigDidBecomeActive);
        sts2_replace_method(svcClass,
                            @selector(applicationDidEnterBackground:),
                            (IMP)sts2_didEnterBackground,
                            (IMP *)&sOrigDidEnterBackground);
        sts2_replace_method(svcClass,
                            @selector(applicationWillEnterForeground:),
                            (IMP)sts2_willEnterForeground,
                            (IMP *)&sOrigWillEnterForeground);
        sts2_replace_method(svcClass,
                            @selector(applicationDidReceiveMemoryWarning:),
                            (IMP)sts2_didReceiveMemoryWarning,
                            (IMP *)&sOrigDidReceiveMemoryWarning);
        sts2_replace_method(svcClass,
                            @selector(applicationWillTerminate:),
                            (IMP)sts2_willTerminate,
                            (IMP *)&sOrigWillTerminate);
    });
}

@end
