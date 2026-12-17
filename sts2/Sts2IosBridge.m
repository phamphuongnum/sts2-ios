#import <AVFoundation/AVFoundation.h>
#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <objc/runtime.h>

typedef void (*Sts2ViewDidAppearIMP)(id, SEL, BOOL);

static Sts2ViewDidAppearIMP sOrigGdtViewDidAppear = NULL;
static id sAudioInterruptionObserver = nil;

static UIRectEdge sts2_gdt_deferEdges(id self, SEL _cmd) {
    (void)self;
    (void)_cmd;
    return UIRectEdgeAll;
}

static void sts2_gdt_viewDidAppear(id self, SEL _cmd, BOOL animated) {
    if (sOrigGdtViewDidAppear) {
        sOrigGdtViewDidAppear(self, _cmd, animated);
    }
    if ([self respondsToSelector:@selector(setNeedsUpdateOfScreenEdgesDeferringSystemGestures)]) {
        [(UIViewController *)self setNeedsUpdateOfScreenEdgesDeferringSystemGestures];
    }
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
    });
}

@end

__attribute__((visibility("default"), used))
int sts2_ios_thermal_state(void) {
    return (int)[[NSProcessInfo processInfo] thermalState];
}
