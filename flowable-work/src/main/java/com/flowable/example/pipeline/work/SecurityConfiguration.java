package com.flowable.example.pipeline.work;

import jakarta.servlet.DispatcherType;

import org.springframework.beans.factory.ObjectProvider;
import org.springframework.context.ApplicationContext;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.core.annotation.Order;
import org.springframework.http.HttpStatus;
import org.springframework.security.config.Customizer;
import org.springframework.security.config.annotation.web.builders.HttpSecurity;
import org.springframework.security.config.annotation.web.configuration.EnableWebSecurity;
import org.springframework.security.oauth2.client.oidc.web.logout.OidcClientInitiatedLogoutSuccessHandler;
import org.springframework.security.oauth2.jwt.JwtDecoder;
import org.springframework.security.web.SecurityFilterChain;
import org.springframework.security.web.authentication.HttpStatusEntryPoint;
import org.springframework.security.web.context.HttpSessionSecurityContextRepository;
import org.springframework.security.web.savedrequest.RequestCacheAwareFilter;
import org.springframework.security.web.util.matcher.AnyRequestMatcher;
import org.springframework.security.web.util.matcher.DispatcherTypeRequestMatcher;
import org.springframework.security.web.util.matcher.RequestHeaderRequestMatcher;
import org.springframework.security.web.util.matcher.RequestMatchers;

import com.flowable.autoconfigure.security.FlowableHttpSecurityCustomizer;
import com.flowable.autoconfigure.security.PlatformStaticResourceLocation;
import com.flowable.autoconfigure.security.servlet.PlatformPathRequest;
import com.flowable.core.spring.security.token.FlowableJwtResourceServerConfigurer;
import com.flowable.core.spring.security.web.savedrequest.MatchingRequestParameterNameRemovalRedirectFilter;

@Configuration(proxyBeanMethods = false)
@EnableWebSecurity
public class SecurityConfiguration {

    @Bean
    @Order(10)
    public SecurityFilterChain oauthDefaultSecurity(
            HttpSecurity http,
            ObjectProvider<FlowableHttpSecurityCustomizer> httpSecurityCustomizers,
            ObjectProvider<OidcClientInitiatedLogoutSuccessHandler> oidcLogoutHandlerProvider
    ) throws Exception {

        for (FlowableHttpSecurityCustomizer customizer : httpSecurityCustomizers.orderedStream().toList()) {
            customizer.customize(http);
        }

        http.exceptionHandling(ex -> ex
                .defaultAuthenticationEntryPointFor(new HttpStatusEntryPoint(HttpStatus.UNAUTHORIZED),
                        RequestMatchers.not(AnyRequestMatcher.INSTANCE))
                .defaultAuthenticationEntryPointFor((req, res, e) -> {},
                        new DispatcherTypeRequestMatcher(DispatcherType.ERROR))
                .defaultAuthenticationEntryPointFor(new HttpStatusEntryPoint(HttpStatus.UNAUTHORIZED),
                        new RequestHeaderRequestMatcher("X-Requested-With", "XMLHttpRequest"))
        );

        http.authorizeHttpRequests(configurer -> configurer
                .requestMatchers(PlatformPathRequest.toStaticResources().at(PlatformStaticResourceLocation.FAVICON)).permitAll()
                .anyRequest().authenticated()
        );

        HttpSessionSecurityContextRepository repo = new HttpSessionSecurityContextRepository();
        repo.setDisableUrlRewriting(true);
        http.securityContext(sc -> sc.securityContextRepository(repo));

        http.addFilterAfter(new MatchingRequestParameterNameRemovalRedirectFilter(), RequestCacheAwareFilter.class);

        http.oauth2Login(Customizer.withDefaults());
        http.oauth2Client(Customizer.withDefaults());
        http.logout(logout -> {
            logout.logoutUrl("/auth/logout").logoutSuccessUrl("/");
            oidcLogoutHandlerProvider.ifAvailable(logout::logoutSuccessHandler);
        });

        // Wire Bearer JWT validation if a JwtDecoder is available and Flowable hasn't already registered its own
        ApplicationContext ctx = http.getSharedObject(ApplicationContext.class);
        JwtDecoder jwtDecoder = ctx.getBeanProvider(JwtDecoder.class).getIfAvailable();
        if (jwtDecoder != null && http.getConfigurer(FlowableJwtResourceServerConfigurer.class) == null) {
            http.oauth2ResourceServer(rs -> rs.jwt(Customizer.withDefaults()));
        }

        return http.build();
    }
}
