package com.vela.app.ui.navigation

import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.FiniteAnimationSpec
import androidx.compose.animation.core.spring
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.unit.IntOffset

/**
 * 全应用页面转场，遵循 M3 Expressive 物理弹簧规格：
 * - 位移与缩放使用轻微过冲的 spatial spring，替代生硬的固定时长 tween；
 * - 透明度使用临界阻尼 effects spring，保证切页利落无残影。
 */
internal object NavTransitions {
    const val SLIDE_FRACTION = 0.28f
    const val POP_SLIDE_FRACTION = 1f
    const val ENTER_SCALE = 0.96f
    const val POP_SCALE = 0.92f
    const val TAB_ENTER_SCALE = 0.96f
    const val DURATION_MS = 320

    private fun <T> spatialSpec(): FiniteAnimationSpec<T> = spring(
        dampingRatio = 0.86f,
        stiffness = 420f
    )

    private fun <T> fastSpatialSpec(): FiniteAnimationSpec<T> = spring(
        dampingRatio = 0.82f,
        stiffness = 620f
    )

    private fun <T> effectsSpec(): FiniteAnimationSpec<T> = spring(
        dampingRatio = 1f,
        stiffness = 1600f
    )

    private fun <T> fastEffectsSpec(): FiniteAnimationSpec<T> = spring(
        dampingRatio = 1f,
        stiffness = 3200f
    )

    fun enter(): EnterTransition {
        return fadeIn(animationSpec = effectsSpec()) +
            scaleIn(
                animationSpec = spatialSpec(),
                initialScale = ENTER_SCALE,
                transformOrigin = TransformOrigin.Center
            ) +
            slideInHorizontally(animationSpec = spatialSpec<IntOffset>()) { width ->
                (width * SLIDE_FRACTION).toInt().coerceAtLeast(1)
            }
    }

    fun exit(): ExitTransition {
        return fadeOut(animationSpec = effectsSpec()) +
            slideOutHorizontally(animationSpec = spatialSpec<IntOffset>()) { width ->
                -(width * (SLIDE_FRACTION * 0.65f)).toInt().coerceAtLeast(1)
            }
    }

    fun popEnter(): EnterTransition {
        return fadeIn(animationSpec = effectsSpec()) +
            scaleIn(
                animationSpec = spatialSpec(),
                initialScale = 0.97f,
                transformOrigin = TransformOrigin.Center
            ) +
            slideInHorizontally(animationSpec = spatialSpec<IntOffset>()) { width ->
                -(width * (SLIDE_FRACTION * 0.65f)).toInt().coerceAtLeast(1)
            }
    }

    fun popExit(): ExitTransition {
        return fadeOut(animationSpec = fastEffectsSpec()) +
            scaleOut(
                animationSpec = fastSpatialSpec(),
                targetScale = POP_SCALE,
                transformOrigin = TransformOrigin.Center
            ) +
            slideOutHorizontally(animationSpec = spatialSpec<IntOffset>()) { width ->
                (width * POP_SLIDE_FRACTION).toInt().coerceAtLeast(1)
            }
    }

    fun tabEnter(): EnterTransition {
        return fadeIn(animationSpec = effectsSpec()) +
            scaleIn(
                animationSpec = fastSpatialSpec(),
                initialScale = TAB_ENTER_SCALE,
                transformOrigin = TransformOrigin.Center
            )
    }

    fun tabExit(): ExitTransition {
        return fadeOut(animationSpec = fastEffectsSpec())
    }
}
