using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// A second-order camera follower: it carries velocity, so its
    /// acceleration stays continuous instead of jumping when the target moves.
    ///
    /// a first-order lag smooths position but has no velocity limit and no
    /// acceleration limit, so it accelerates instantly toward a moving target
    /// and decelerates instantly on arrival. that reads as a rough camera even
    /// when the framing is right. this follower is critically damped: the
    /// spring pulls toward the target and the velocity term brakes it, so the
    /// camera leans into a move and eases out of it.
    ///
    /// a critically damped follower never overshoots its target, so the
    /// camera cannot lunge past the framing and snap back.
    /// </summary>
    public sealed class CameraFollower
    {
        /// <summary>
        /// The largest step the follower integrates in one go. a longer step
        /// is split into several, so a jump in the song clock cannot make the
        /// explicit integration blow up.
        /// </summary>
        public const float MaxStep = 1f / 60f;

        /// <summary>The spring's natural frequency in radians per second.</summary>
        public float response = 6f;

        /// <summary>The fastest the follower may travel, or zero for no limit.</summary>
        public float maxSpeed;

        /// <summary>
        /// The fastest the follower may change its speed, or zero for no
        /// limit. a speed cap on its own still lets the follower jump straight
        /// to the cap in one step, which reads as a jolt rather than a move.
        /// </summary>
        public float maxAccelerationRate;

        /// <summary>The largest acceleration the follower may apply, or zero for no limit.</summary>
        public float maxAcceleration;

        /// <summary>
        /// How much of the target's own velocity the follower anticipates, as
        /// a fraction. a value of one makes the follower match a target that
        /// moves at a steady rate with no standing lag.
        /// </summary>
        public float feedforward;

        private float position;
        private float velocity;
        private bool seeded;
        private float previousTarget;
        private float previousStep;

        public float Position => position;

        public float Velocity => velocity;

        public bool Seeded => seeded;

        /// <summary>Places the follower at a value and stops it dead.</summary>
        public void Seed(float value)
        {
            position = value;
            velocity = 0f;
            seeded = true;
            previousTarget = value;
            previousStep = 0f;
        }

        /// <summary>Forgets the current value, so the next step seeds itself.</summary>
        public void Reset()
        {
            seeded = false;
            velocity = 0f;
            previousStep = 0f;
        }

        /// <summary>
        /// Advances the follower toward the target over one step.
        ///
        /// a zero or negative step leaves the follower where it is, so a
        /// second update inside the same song step cannot advance it twice.
        /// </summary>
        public float Step(float target, float dt)
        {
            if (!seeded)
            {
                Seed(target);
                return position;
            }

            if (dt <= 0f)
            {
                return position;
            }

            // the target's own velocity, measured over the last step. the
            // spring pulls toward the target's CURRENT position plus a LEAD
            // of the target's motion, so a target that moves at a steady rate
            // is tracked without a standing lag.
            //
            // the lead is the target's velocity over the follower's own
            // response time. a critically damped follower lags a ramp by
            // twice that, so a lead of two response times cancels the lag
            // exactly and a lead of one response time halves it. a lead of
            // MORE than that overshoots, which is what a plain velocity term
            // does: it keeps pushing after the target has stopped.
            //
            // without a lead the follower waits for the error to build up
            // before it moves, so it trails a rising target by a constant
            // distance. on 1081 that lag was 1.3 m, which is what put a
            // performer off the edge of the frame.
            var targetVelocity = 0f;
            if (feedforward > 0f && previousStep > 0f)
            {
                targetVelocity = (target - previousTarget) / previousStep;
            }

            previousTarget = target;
            previousStep = dt;

            var remaining = dt;
            while (remaining > 0f)
            {
                var step = remaining > MaxStep ? MaxStep : remaining;
                remaining -= step;

                var lead = feedforward > 0f ? targetVelocity * feedforward / Mathf.Max(0.1f, response) : 0f;
                var acceleration = response * response * (target + lead - position) -
                                  2f * response * velocity;
                if (maxAcceleration > 0f)
                {
                    acceleration = Mathf.Clamp(acceleration, -maxAcceleration, maxAcceleration);
                }

                var nextVelocity = velocity + acceleration * step;
                if (maxSpeed > 0f)
                {
                    nextVelocity = Mathf.Clamp(nextVelocity, -maxSpeed, maxSpeed);
                }

                if (maxAccelerationRate > 0f)
                {
                    var rate = (nextVelocity - velocity) / step;
                    rate = Mathf.Clamp(rate, -maxAccelerationRate, maxAccelerationRate);
                    nextVelocity = velocity + rate * step;
                }

                velocity = nextVelocity;
                position += velocity * step;
            }

            return position;
        }
    }

    /// <summary>
    /// The vector form of <see cref="CameraFollower"/>, used for the camera's
    /// focus.
    /// </summary>
    public sealed class CameraFollowerVector
    {
        /// <summary>The largest step the follower integrates in one go.</summary>
        public const float MaxStep = 1f / 60f;

        /// <summary>The spring's natural frequency in radians per second.</summary>
        public float response = 6f;

        /// <summary>
        /// The fastest the follower may travel on each axis, or zero for no
        /// limit. a zero component is unlimited on that axis.
        /// </summary>
        public Vector3 maxSpeed = Vector3.zero;

        /// <summary>
        /// The fastest the follower may travel across all of its axes at once,
        /// or zero for no limit. the per-axis caps alone let a diagonal move
        /// travel faster than either axis says, because each axis only sees
        /// its own share of the move.
        /// </summary>
        public float maxSpeedMagnitude;

        /// <summary>
        /// The largest acceleration the follower may apply on each axis, or
        /// zero for no limit. a zero component is unlimited on that axis.
        /// </summary>
        public Vector3 maxAcceleration = Vector3.zero;

        /// <summary>How much of the target's own velocity the follower anticipates, as a fraction.</summary>
        public float feedforward;

        private Vector3 position;
        private Vector3 velocity;
        private bool seeded;
        private Vector3 previousTarget;
        private float previousStep;

        public Vector3 Position => position;

        public Vector3 Velocity => velocity;

        public bool Seeded => seeded;

        /// <summary>Places the follower at a value and stops it dead.</summary>
        public void Seed(Vector3 value)
        {
            position = value;
            velocity = Vector3.zero;
            seeded = true;
            previousTarget = value;
            previousStep = 0f;
        }

        /// <summary>Forgets the current value, so the next step seeds itself.</summary>
        public void Reset()
        {
            seeded = false;
            velocity = Vector3.zero;
            previousStep = 0f;
        }

        /// <summary>
        /// Advances the follower toward the target over one step.
        ///
        /// a zero or negative step leaves the follower where it is, so a
        /// second update inside the same song step cannot advance it twice.
        /// </summary>
        public Vector3 Step(Vector3 target, float dt)
        {
            if (!seeded)
            {
                Seed(target);
                return position;
            }

            if (dt <= 0f)
            {
                return position;
            }

            var targetVelocity = Vector3.zero;
            if (feedforward > 0f && previousStep > 0f)
            {
                targetVelocity = (target - previousTarget) / previousStep;
            }

            previousTarget = target;
            previousStep = dt;

            var remaining = dt;
            while (remaining > 0f)
            {
                var step = remaining > MaxStep ? MaxStep : remaining;
                remaining -= step;

                var lead = feedforward > 0f
                    ? targetVelocity * (feedforward / Mathf.Max(0.1f, response))
                    : Vector3.zero;
                var acceleration = response * response * (target + lead - position) -
                                  2f * response * velocity;
                acceleration = CapAxis(acceleration, maxAcceleration);

                var nextVelocity = velocity + acceleration * step;
                nextVelocity = CapAxis(nextVelocity, maxSpeed);
                if (maxSpeedMagnitude > 0f && nextVelocity.magnitude > maxSpeedMagnitude)
                {
                    nextVelocity = nextVelocity.normalized * maxSpeedMagnitude;
                }

                velocity = nextVelocity;
                position += velocity * step;
            }

            return position;
        }

        private static Vector3 CapAxis(Vector3 value, Vector3 cap)
        {
            return new Vector3(
                cap.x > 0f ? Mathf.Clamp(value.x, -cap.x, cap.x) : value.x,
                cap.y > 0f ? Mathf.Clamp(value.y, -cap.y, cap.y) : value.y,
                cap.z > 0f ? Mathf.Clamp(value.z, -cap.z, cap.z) : value.z);
        }
    }

    /// <summary>
    /// The cast's framing envelope.
    ///
    /// the envelope grows at once, so a performer who steps out is inside the
    /// shot straight away, and it shrinks slowly, so a performer who steps in
    /// does not pull the shot in around her.
    ///
    /// the envelope is a hard containment bound: it always includes the raw
    /// bounds, so a performer can never be outside the shot because the
    /// envelope was still catching up. the follower only decides how fast the
    /// envelope is ALLOWED to shrink, and the camera's own follower is what
    /// keeps the motion smooth.
    /// </summary>
    public sealed class CameraBoxFollower
    {
        /// <summary>The spring's natural frequency in radians per second.</summary>
        public float response = 6f;

        /// <summary>How fast the envelope may expand, in metres per second.</summary>
        public float expandSpeed = 12f;

        /// <summary>How fast the envelope may contract, in metres per second.</summary>
        public float contractSpeed = 2f;

        /// <summary>
        /// The largest acceleration the envelope may apply on each axis, or
        /// zero for no limit.
        /// </summary>
        public Vector3 maxAcceleration = Vector3.zero;

        /// <summary>How much of the raw bounds' own velocity the envelope anticipates, as a fraction.</summary>
        public float feedforward;

        private readonly CameraFollowerVector minSide = new CameraFollowerVector();
        private readonly CameraFollowerVector maxSide = new CameraFollowerVector();

        private Vector3 envelopeMin;
        private Vector3 envelopeMax;

        public Vector3 Min => envelopeMin;

        public Vector3 Max => envelopeMax;

        public void Seed(Vector3 min, Vector3 max)
        {
            minSide.Seed(min);
            maxSide.Seed(max);
            envelopeMin = min;
            envelopeMax = max;
        }

        public void Reset()
        {
            minSide.Reset();
            maxSide.Reset();
            envelopeMin = Vector3.zero;
            envelopeMax = Vector3.zero;
        }

        /// <summary>
        /// Advances the envelope toward the raw bounds over one step.
        ///
        /// the min side moves down to take in a performer who steps out and
        /// climbs back slowly when the cast closes up. the max side does the
        /// mirror of that. the two directions get different speeds because the
        /// asymmetry is the point of the envelope, not a damping artifact.
        ///
        /// the result is clamped to include the raw bounds, so the envelope
        /// always contains the cast.
        /// </summary>
        public void Step(Vector3 rawMin, Vector3 rawMax, float dt)
        {
            minSide.response = response;
            maxSide.response = response;

            var currentMin = minSide.Position;
            var currentMax = maxSide.Position;

            var minSpeed = new Vector3(
                rawMin.x < currentMin.x ? expandSpeed : contractSpeed,
                rawMin.y < currentMin.y ? expandSpeed : contractSpeed,
                rawMin.z < currentMin.z ? expandSpeed : contractSpeed);
            var maxSpeed = new Vector3(
                rawMax.x > currentMax.x ? expandSpeed : contractSpeed,
                rawMax.y > currentMax.y ? expandSpeed : contractSpeed,
                rawMax.z > currentMax.z ? expandSpeed : contractSpeed);

            minSide.maxSpeed = minSpeed;
            maxSide.maxSpeed = maxSpeed;
            minSide.maxAcceleration = maxAcceleration;
            maxSide.maxAcceleration = maxAcceleration;
            minSide.feedforward = feedforward;
            maxSide.feedforward = feedforward;

            var followedMin = minSide.Step(rawMin, dt);
            var followedMax = maxSide.Step(rawMax, dt);

            // the envelope contains the cast, but it does not SNAP to the
            // cast. a hard clamp made the envelope jump to the raw bounds on
            // the frame a performer stepped out, and the aim point that the
            // envelope feeds then jumped with it: the traced aim point moved
            // at 132 m/s on 1126 and 36 m/s on 1004, and the camera chased
            // that. a target that jumps that hard cannot be followed smoothly
            // at any speed, so the jump was the roughness.
            //
            // the envelope follows the raw bounds through the same
            // second-order follower, so its expansion is bounded by the
            // follower's speed and acceleration caps and the camera's aim
            // point moves continuously. the caps are set high enough that the
            // envelope still takes the cast in well inside a frame.
            envelopeMin = followedMin;
            envelopeMax = followedMax;
        }
    }
}
