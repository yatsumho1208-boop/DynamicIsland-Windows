using DynamicIsland.Core.Animation;
using Xunit;

namespace DynamicIsland.Core.Tests;

public sealed class Spring1DTests
{
    [Fact]
    public void Update_ConvergesToTargetAndSettles()
    {
        var spring = new Spring1D(0, stiffness: 320, damping: 32, precision: 0.1);
        spring.SetTarget(200);

        for (var i = 0; i < 240; i++)
            spring.Update(1.0 / 60.0);

        Assert.True(spring.IsSettled);
        Assert.Equal(200.0, spring.Value, 3);
    }

    [Fact]
    public void Retarget_PreservesVelocityAndReachesNewTarget()
    {
        var spring = new Spring1D(0, stiffness: 280, damping: 24, precision: 0.1);
        spring.SetTarget(300);

        for (var i = 0; i < 5; i++)
            spring.Update(1.0 / 60.0);

        var velocityBefore = spring.Velocity;
        Assert.True(velocityBefore > 0);

        spring.SetTarget(50);
        Assert.Equal(velocityBefore, spring.Velocity);

        for (var i = 0; i < 300; i++)
            spring.Update(1.0 / 60.0);

        Assert.True(spring.IsSettled);
        Assert.Equal(50.0, spring.Value, 3);
    }
}
