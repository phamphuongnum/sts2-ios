#import <AVFoundation/AVFoundation.h>
#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <objc/runtime.h>
#import <os/proc.h>

typedef void (*Sts2ViewDidAppearIMP)(id, SEL, BOOL);

static Sts2ViewDidAppearIMP sOrigGdtViewDidAppear = NULL;
static id sAudioInterruptionObserver = nil;
static id sLaunchBackupObserver = nil;
static id sBackgroundBackupObserver = nil;
static id sActiveGestureObserver = nil;

static void sts2_exclude_transient_documents_from_backup(void) {
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSArray<NSString *> *docs = NSSearchPathForDirectoriesInDomains(NSDocumentDirectory, NSUserDomainMask, YES);
        NSString *docsDir = docs.firstObject;
        if (!docsDir.length) {
            return;
        }
        NSFileManager *fm = [NSFileManager defaultManager];
        NSArray<NSString *> *relativePaths = @[
            @"logs",
            @"shader_cache",
            @"vulkan",
            @"warmed_scenes_v1.txt",
            @"warmed_scenes_v2.txt",
            @"port_warmup_stats_v1.txt",
            @"port_warmup_stats_v2.txt",
            @"port_diag.txt",
            @"port_log.txt",
            @"port_log.prev.txt",
            @"hitch_log.txt",
            @"audioprobe.txt",
        ];
        for (NSString *rel in relativePaths) {
            NSString *fullPath = [docsDir stringByAppendingPathComponent:rel];
            if (![fm fileExistsAtPath:fullPath]) {
                continue;
            }
            NSURL *url = [NSURL fileURLWithPath:fullPath];
            NSError *err = nil;
            if (![url setResourceValue:@YES forKey:NSURLIsExcludedFromBackupKey error:&err]) {
                NSLog(@"[Sts2IosBridge] Failed to exclude %@ from iCloud backup: %@", rel, err);
            }
        }
    });
}

static void sts2_install_backup_exclusions(void) {
    NSNotificationCenter *nc = [NSNotificationCenter defaultCenter];
    sLaunchBackupObserver = [nc addObserverForName:UIApplicationDidFinishLaunchingNotification
                                            object:nil
                                             queue:nil
                                        usingBlock:^(__unused NSNotification *note) {
                                            sts2_exclude_transient_documents_from_backup();
                                        }];
    sBackgroundBackupObserver = [nc addObserverForName:UIApplicationDidEnterBackgroundNotification
                                                object:nil
                                                 queue:nil
                                            usingBlock:^(__unused NSNotification *note) {
                                                sts2_exclude_transient_documents_from_backup();
                                            }];
}

static UIRectEdge sts2_gdt_deferEdges(id self, SEL _cmd) {
    (void)self;
    (void)_cmd;
    return UIRectEdgeAll;
}

// Keep the home indicator visible: when hidden, iOS does not defer the first bottom-edge swipe.
static BOOL sts2_gdt_hidesHomeIndicator(id self, SEL _cmd) {
    (void)self;
    (void)_cmd;
    return NO;
}

static void sts2_refresh_system_gestures_for_vc(UIViewController *controller) {
    if (!controller) {
        return;
    }
    if ([controller respondsToSelector:@selector(setNeedsUpdateOfScreenEdgesDeferringSystemGestures)]) {
        [controller setNeedsUpdateOfScreenEdgesDeferringSystemGestures];
    }
    if ([controller respondsToSelector:@selector(setNeedsUpdateOfHomeIndicatorAutoHidden)]) {
        [controller setNeedsUpdateOfHomeIndicatorAutoHidden];
    }
}

static void sts2_gdt_viewDidAppear(id self, SEL _cmd, BOOL animated) {
    if (sOrigGdtViewDidAppear) {
        sOrigGdtViewDidAppear(self, _cmd, animated);
    }
    sts2_refresh_system_gestures_for_vc((UIViewController *)self);
}

static void sts2_install_gdt_home_indicator_deferral(void) {
    Class gdtClass = NSClassFromString(@"GDTViewController");
    if (!gdtClass) {
        NSLog(@"[Sts2IosBridge] GDTViewController not found; skipping home-indicator deferral.");
        return;
    }

    SEL deferSel = @selector(preferredScreenEdgesDeferringSystemGestures);
    Method baseDefer = class_getInstanceMethod([UIViewController class], deferSel);
    const char *deferTypes = baseDefer ? method_getTypeEncoding(baseDefer) : "Q@:";
    class_replaceMethod(gdtClass, deferSel, (IMP)sts2_gdt_deferEdges, deferTypes);

    SEL hideSel = @selector(prefersHomeIndicatorAutoHidden);
    Method baseHide = class_getInstanceMethod([UIViewController class], hideSel);
    const char *hideTypes = baseHide ? method_getTypeEncoding(baseHide) : "B@:";
    class_replaceMethod(gdtClass, hideSel, (IMP)sts2_gdt_hidesHomeIndicator, hideTypes);

    SEL appearSel = @selector(viewDidAppear:);
    Method appearMethod = class_getInstanceMethod(gdtClass, appearSel);
    if (appearMethod) {
        const char *appearTypes = method_getTypeEncoding(appearMethod);
        if (class_addMethod(gdtClass, appearSel, (IMP)sts2_gdt_viewDidAppear, appearTypes)) {
            sOrigGdtViewDidAppear = (Sts2ViewDidAppearIMP)method_getImplementation(appearMethod);
        } else {
            sOrigGdtViewDidAppear = (Sts2ViewDidAppearIMP)method_setImplementation(appearMethod, (IMP)sts2_gdt_viewDidAppear);
        }
    }

    sActiveGestureObserver = [[NSNotificationCenter defaultCenter]
        addObserverForName:UIApplicationDidBecomeActiveNotification
                    object:nil
                     queue:[NSOperationQueue mainQueue]
                usingBlock:^(__unused NSNotification *note) {
                    for (UIScene *scene in UIApplication.sharedApplication.connectedScenes) {
                        if (![scene isKindOfClass:UIWindowScene.class]) {
                            continue;
                        }
                        for (UIWindow *window in ((UIWindowScene *)scene).windows) {
                            sts2_refresh_system_gestures_for_vc(window.rootViewController);
                        }
                    }
                }];
}

static void sts2_install_audio_interruption_handler(void) {
    sAudioInterruptionObserver = [[NSNotificationCenter defaultCenter]
        addObserverForName:AVAudioSessionInterruptionNotification
                    object:[AVAudioSession sharedInstance]
                     queue:[NSOperationQueue mainQueue]
                usingBlock:^(NSNotification *note) {
                    NSNumber *typeNum = note.userInfo[AVAudioSessionInterruptionTypeKey];
                    if (!typeNum) {
                        return;
                    }
                    AVAudioSessionInterruptionType type =
                        (AVAudioSessionInterruptionType)[typeNum unsignedIntegerValue];
                    if (type == AVAudioSessionInterruptionTypeEnded) {
                        NSError *err = nil;
                        if (![[AVAudioSession sharedInstance] setActive:YES error:&err]) {
                            NSLog(@"[Sts2IosBridge] Failed to reactivate AVAudioSession after interruption: %@", err);
                        }
                    }
                }];
}

@interface Sts2IosBridge : NSObject
@end

@implementation Sts2IosBridge

+ (void)load {
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        sts2_install_gdt_home_indicator_deferral();
        sts2_install_audio_interruption_handler();
        sts2_install_backup_exclusions();
    });
}

@end

__attribute__((visibility("default"), used))
int sts2_ios_thermal_state(void) {
    return (int)[[NSProcessInfo processInfo] thermalState];
}

__attribute__((visibility("default"), used))
int sts2_ios_available_memory_mb(void) {
    return (int)(os_proc_available_memory() / (1024ULL * 1024ULL));
}

__attribute__((visibility("default"), used))
void sts2_ios_haptic_impact(int style) {
    dispatch_async(dispatch_get_main_queue(), ^{
        if (style == 0) {
            UISelectionFeedbackGenerator *generator = [[UISelectionFeedbackGenerator alloc] init];
            [generator prepare];
            [generator selectionChanged];
            return;
        }
        UIImpactFeedbackStyle impact = (style == 1) ? UIImpactFeedbackStyleMedium : UIImpactFeedbackStyleLight;
        UIImpactFeedbackGenerator *generator = [[UIImpactFeedbackGenerator alloc] initWithStyle:impact];
        [generator prepare];
        [generator impactOccurred];
    });
}

__attribute__((visibility("default"), used))
void sts2_ios_haptic_notify(int kind) {
    dispatch_async(dispatch_get_main_queue(), ^{
        UINotificationFeedbackType type = (kind == 1) ? UINotificationFeedbackTypeWarning
                                        : (kind == 2) ? UINotificationFeedbackTypeError
                                                      : UINotificationFeedbackTypeSuccess;
        UINotificationFeedbackGenerator *generator = [[UINotificationFeedbackGenerator alloc] init];
        [generator prepare];
        [generator notificationOccurred:type];
    });
}
