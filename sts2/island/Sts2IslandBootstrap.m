#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <objc/runtime.h>

extern void sts2_island_bootstrap(void);

static UIRectEdge sts2_deferEdges(id self, SEL _cmd) {
    return UIRectEdgeAll;
}

@implementation UIViewController (Sts2DeferSystemGestures)

- (void)sts2_viewDidAppear:(BOOL)animated {
    [self sts2_viewDidAppear:animated];
    Class cls = [self class];
    SEL sel = @selector(preferredScreenEdgesDeferringSystemGestures);
    if (class_getMethodImplementation(cls, sel) != (IMP)sts2_deferEdges) {
        Method base = class_getInstanceMethod([UIViewController class], sel);
        class_replaceMethod(cls, sel, (IMP)sts2_deferEdges, base ? method_getTypeEncoding(base) : "Q@:");
    }
    [self setNeedsUpdateOfScreenEdgesDeferringSystemGestures];
}

@end

@interface Sts2IslandBootstrap : NSObject
@end

@implementation Sts2IslandBootstrap

+ (void)load {
    sts2_island_bootstrap();
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        Class cls = [UIViewController class];
        Method orig = class_getInstanceMethod(cls, @selector(viewDidAppear:));
        Method swiz = class_getInstanceMethod(cls, @selector(sts2_viewDidAppear:));
        if (orig && swiz) {
            method_exchangeImplementations(orig, swiz);
        }
    });
}

@end

__attribute__((visibility("default"), used))
int sts2_ios_thermal_state(void) {
    return (int)[[NSProcessInfo processInfo] thermalState];
}
