#pragma once

// Helper macros shared by the vendored CLAP headers (subset of CLAP 1.2.6, MIT).

#define CLAP_STRINGIFY_(x) #x
#define CLAP_STRINGIFY(x) CLAP_STRINGIFY_(x)
#define CLAP_CONCAT_(a, b) a##b
#define CLAP_CONCAT(a, b) CLAP_CONCAT_(a, b)

#if defined(_WIN32)
#   define CLAP_EXPORT __declspec(dllexport)
#elif defined(__GNUC__) || defined(__clang__)
#   define CLAP_EXPORT __attribute__((visibility("default")))
#else
#   define CLAP_EXPORT
#endif

#ifdef __cplusplus
#   define CLAP_EXTERN extern "C"
#else
#   define CLAP_EXTERN extern
#endif

#if defined(_WIN32)
#   define CLAP_ABI __cdecl
#else
#   define CLAP_ABI
#endif

#if defined(__cplusplus) && __cplusplus >= 201703L
#   define CLAP_NODISCARD [[nodiscard]]
#elif defined(__STDC_VERSION__) && __STDC_VERSION__ >= 202311L
#   define CLAP_NODISCARD [[nodiscard]]
#elif defined(__GNUC__) || defined(__clang__)
#   define CLAP_NODISCARD __attribute__((warn_unused_result))
#else
#   define CLAP_NODISCARD
#endif

#if defined(__cplusplus) && __cplusplus >= 201103L
#   define CLAP_CONSTEXPR constexpr
#elif defined(__STDC_VERSION__) && __STDC_VERSION__ >= 202311L
#   define CLAP_CONSTEXPR constexpr
#else
#   define CLAP_CONSTEXPR
#endif
